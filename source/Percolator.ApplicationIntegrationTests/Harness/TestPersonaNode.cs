namespace Percolator.ApplicationIntegrationTests.Harness;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Percolator.Application.Channels.Events;
using Percolator.Application.Connections;
using Percolator.Application.Delivery;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.DependencyInjection;
using Percolator.Application.Handshake;
using Percolator.Application.Ingress;
using Percolator.Application.Invitations;
using Percolator.Application.Ports;
using Percolator.Application.Profiles.Events;
using Percolator.Application.Session.Events;
using Percolator.Application.Session.Ports;
using Percolator.Apps.Chat.DependencyInjection;
using Percolator.Apps.Chat.Features.GroupInvitations;
using Percolator.Apps.Chat.Features.Groups;
using Percolator.Apps.Chat.Features.Introductions;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Apps.Chat.Features.Profiles;
using Percolator.Apps.FileTransfer.DependencyInjection;
using Percolator.Apps.FileTransfer.Features.IngressControl;
using Percolator.Apps.FileTransfer.Ports;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.DependencyInjection;
using Percolator.Infrastructure.Persistence;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Transport;
using Percolator.Infrastructure.Transport.Workers;
using Percolator.Infrastructure.Vault;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Events;
using Percolator.PluginSdk.Profiles;
using PluginDeliveryRoute = Percolator.PluginSdk.DeliveryRoute;

public sealed class TestPersonaNode : IAsyncDisposable
{
    private readonly SqliteConnection? _keeperConnection;
    private readonly ServiceProvider _serviceProvider;
    private readonly List<IHostedService> _hostedServices = new();
    private readonly MasterKeyHandle _masterKeyHandle;
    private readonly string? _ephemeralBlobDir;
    private CancellationTokenSource _drainCts = new();
    private Task? _drainLoopTask;
    private int _disposed;

    public PublicIdentityId IdentityId { get; }
    public DeviceId DeviceId { get; } = DeviceId.Primary;
    public string DisplayName { get; }
    public IServiceProvider Services => _serviceProvider;
    public byte[]? ExpectedAvatarSha256 { get; internal set; }
    public uint PublishedProfileRevision { get; internal set; }

    private TestPersonaNode(
        SqliteConnection? keeperConnection,
        ServiceProvider serviceProvider,
        MasterKeyHandle masterKeyHandle,
        PublicIdentityId identityId,
        string displayName,
        string? ephemeralBlobDir)
    {
        _keeperConnection = keeperConnection;
        _serviceProvider = serviceProvider;
        _masterKeyHandle = masterKeyHandle;
        IdentityId = identityId;
        DisplayName = displayName;
        _ephemeralBlobDir = ephemeralBlobDir;
    }

    public static Task<TestPersonaNode> CreateAsync(
        string displayName = "Persona",
        string? sqliteFilePath = null,
        bool blockDirectIce = false) =>
        CreateCoreAsync(PublicIdentityId.New(), displayName, sqliteFilePath, isUnlockExisting: false, blockDirectIce);

    public static Task<TestPersonaNode> UnlockFromVaultFileAsync(
        PublicIdentityId existingPersonaId,
        string displayName,
        string sqliteFilePath) =>
        CreateCoreAsync(existingPersonaId, displayName, sqliteFilePath, isUnlockExisting: true, blockDirectIce: false);

    private static async Task<TestPersonaNode> CreateCoreAsync(
        PublicIdentityId personaId,
        string displayName,
        string? sqliteFilePath,
        bool isUnlockExisting,
        bool blockDirectIce)
    {
        SQLitePCL.Batteries_V2.Init();

        bool isFileBacked = !string.IsNullOrWhiteSpace(sqliteFilePath);
        string connectionString = isFileBacked
            ? $"Data Source={sqliteFilePath};Mode=ReadWriteCreate;Pooling=False"
            : $"DataSource=file:persona_{personaId.Value:N}?mode=memory&cache=shared";

        SqliteConnection? keeperConnection = null;
        if (!isFileBacked)
        {
            keeperConnection = new SqliteConnection(connectionString);
            await keeperConnection.OpenAsync().ConfigureAwait(false);
        }

        var masterKey = MasterKeyHandle.GenerateRandom();
        var storageOptions = new VaultStorageOptions
        {
            UseEncryption = false,
            BaseDirectory = isFileBacked ? Path.GetDirectoryName(sqliteFilePath)! : Path.GetTempPath()
        };

        var services = new ServiceCollection();
        services.AddLogging(lb =>
        {
            lb.AddConsole();
            lb.SetMinimumLevel(LogLevel.Warning);
        });

        services.AddSessionCoreInfrastructure(masterKey, storageOptions);
        services.AddVaultPersistenceInfrastructure();

        // SQLite database override (in-memory shared or file-backed vault for lock/unlock testing)
        services.AddDbContextFactory<PercolatorDbContext>((sp, dbOptions) =>
        {
            dbOptions.UseSqlite(connectionString);
        });
        services.AddScoped(sp => sp.GetRequiredService<IDbContextFactory<PercolatorDbContext>>().CreateDbContext());

        services.AddPercolatorApplication();
        services.AddTransportInfrastructure();

        // Fast poll for deterministic outbox testing
        services.AddSingleton(new OutboxDispatchHostOptions
        {
            PollInterval = TimeSpan.FromMilliseconds(50),
            BatchSize = 50
        });

        string? ephemeralBlobDir = null;
        string personaBlobDir;
        if (isFileBacked)
        {
            personaBlobDir = Path.Combine(Path.GetDirectoryName(sqliteFilePath)!, $"blobs_{personaId.Value:N}");
        }
        else
        {
            ephemeralBlobDir = Path.Combine(Path.GetTempPath(), "PercolatorTestPersonaBlobs", $"{personaId.Value:N}_{Guid.NewGuid():N}");
            personaBlobDir = ephemeralBlobDir;
        }

        services.AddBlobStorageInfrastructure();
        services.AddSingleton<ILocalChunkStore>(new Percolator.Infrastructure.Plugins.BlobStorage.LocalFileChunkStore(personaBlobDir));
        services.AddChatInfrastructure();
        services.AddChatApp();
        services.AddFileTransferInfrastructure();
        if (blockDirectIce)
        {
            services.AddSingleton<Percolator.Infrastructure.Plugins.FileTransfer.TransferPeerTransport>();
            services.AddSingleton<ITransferPeerTransport>(sp =>
                new DirectIceBlockingTransportDecorator(
                    sp.GetRequiredService<Percolator.Infrastructure.Plugins.FileTransfer.TransferPeerTransport>()));
        }
        services.AddFileTransferApp();

        services.AddScoped<IPeerConnectionService>(sp => new Percolator.Application.Services.PeerConnectionService(
            personaId,
            sp.GetRequiredService<ILocalDeviceContext>(),
            sp.GetRequiredService<IPreKeyBundleProvider>(),
            sp.GetRequiredService<IHandshakeInitiator>(),
            sp.GetRequiredService<IChannelRepository>(),
            sp.GetRequiredService<IDateTimeProvider>(),
            sp.GetRequiredService<IPeerMailboxRoutingRepository>(),
            sp.GetRequiredService<IPeerContactRepository>(),
            sp.GetRequiredService<IEventPublisher>(),
            sp.GetRequiredService<IInitialHandshakePayloadProvider>(),
            sp.GetRequiredService<IOutboundConnectionWorkflow>(),
            sp.GetRequiredService<IRelayDirectory>()));

        // Decorate IChatMessageRepository to notify ChatMessageReceivedEvent
        services.AddScoped<SqlChatMessageRepository>();
        services.AddScoped<IChatMessageRepository>(sp =>
            new NotifyingChatMessageRepository(
                sp.GetRequiredService<SqlChatMessageRepository>(),
                sp.GetRequiredService<IEventPublisher>()));

        var serviceProvider = services.BuildServiceProvider();

        // Ensure database schema is created and persona identity is provisioned or re-activated
        using (var scope = serviceProvider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PercolatorDbContext>();
            await db.Database.EnsureCreatedAsync().ConfigureAwait(false);

            if (!isUnlockExisting)
            {
                var timeProvider = scope.ServiceProvider.GetRequiredService<IDateTimeProvider>();
                var profileRepo = scope.ServiceProvider.GetRequiredService<IIdentityProfileRepository>();
                var profile = IdentityProfile.Create(personaId, displayName, IdentityRole.UserPersona, timeProvider).Value!;
                await profileRepo.SaveAsync(profile).ConfigureAwait(false);

                var cryptoEngine = scope.ServiceProvider.GetRequiredService<ICryptoEngine>();
                var (priv, pub) = cryptoEngine.GenerateEphemeralKeyPair();
                using var profileKey = ProfileKey.Generate();
                var idKeyStore = scope.ServiceProvider.GetRequiredService<ILocalIdentityKeyStore>();
                await idKeyStore.SaveIdentityKeysAsync(personaId, priv, IdentityKey.FromSpan(pub.Span), profileKey).ConfigureAwait(false);

                var (spkPriv, spkPub) = cryptoEngine.GenerateEphemeralKeyPair();
                var spkSig = cryptoEngine.SignEd25519(priv.Span, spkPub.Span);
                var preKeyStore = scope.ServiceProvider.GetRequiredService<IPrivatePreKeyStore>();
                await preKeyStore.StoreSignedPreKeyAsync(personaId, DeviceId.Primary, spkPriv, spkPub, DeviceLinkProof.FromSpan(spkSig)).ConfigureAwait(false);
            }

            var activeSet = scope.ServiceProvider.GetRequiredService<IActiveIdentitySet>();
            await activeSet.AddAsync(personaId).ConfigureAwait(false);
        }

        var node = new TestPersonaNode(keeperConnection, serviceProvider, masterKey, personaId, displayName, ephemeralBlobDir);

        // Start background workers
        var hostedServices = serviceProvider.GetServices<IHostedService>().ToList();
        foreach (var svc in hostedServices)
        {
            if (svc is not RelayMailboxDrainHost)
            {
                await svc.StartAsync(CancellationToken.None).ConfigureAwait(false);
                node._hostedServices.Add(svc);
            }
        }

        // Start DrainScheduler under node-managed supervisor loop
        var scheduler = serviceProvider.GetRequiredService<DrainScheduler>();
        node._drainLoopTask = Task.Run(() => scheduler.RunAsync(node._drainCts.Token));

        return node;
    }

    public void EnableFileTransfers()
    {
        Services.GetRequiredService<FileTransferIngressFilter>().IsEnabled = true;
    }

    public async Task SendMemberLeftSystemNoticeAsync(ChannelId groupChannelId, PublicIdentityId evictedMemberId)
    {
        using var scope = Services.CreateScope();
        var serializer = scope.ServiceProvider.GetRequiredService<IPayloadSerializer>();
        var payloadSender = scope.ServiceProvider.GetRequiredService<IPayloadSender>();

        var noticeDto = new SystemNoticeDto(
            groupChannelId,
            SystemNoticeType.MemberLeft,
            evictedMemberId,
            (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        var envelope = new ChatPayloadEnvelopeDto(
            ChatPayloadType.SystemNotice,
            serializer.Serialize(noticeDto),
            ReadOnlyMemory<byte>.Empty);
        var wireBytes = serializer.Serialize(envelope);

        var result = await payloadSender.SendPayloadAsync(new OutboundPayloadContext(
            groupChannelId,
            IdentityId,
            RecipientIdentityId: null,
            DeviceId.Primary,
            AppId.Chat,
            wireBytes,
            PluginDeliveryRoute.RelayedGroup)).ConfigureAwait(false);

        if (result.IsFailure)
        {
            throw new InvalidOperationException($"SendMemberLeftSystemNoticeAsync failed: {result.Error!.Code} {result.Error.Description}");
        }
    }

    /// <summary>Thin <see cref="TestRelayServer"/> overload — forwards its endpoint + signing key.</summary>
    public Task LinkRelayAsync(TestRelayServer relay) =>
        LinkRelayAsync(relay.Endpoint, relay.RelaySigningPublicKey);

    public async Task LinkRelayAsync(RelayEndpoint endpoint, IdentityKey relaySigningKey)
    {
        var relayIdentityId = RelayRegistration.DeriveRelayIdentityId(relaySigningKey);
        var relayDir = Services.GetRequiredService<IRelayDirectory>();
        var reg = await relayDir.RegisterRemoteRelayAsync(endpoint, relaySigningKey).ConfigureAwait(false);
        if (reg.IsFailure) throw new InvalidOperationException($"RegisterRemoteRelay failed: {reg.Error.Code} {reg.Error.Description}");

        var link = await relayDir.LinkIdentityAsync(relayIdentityId, IdentityId, DeviceId).ConfigureAwait(false);
        if (link.IsFailure) throw new InvalidOperationException($"LinkIdentity failed: {link.Error.Code} {link.Error.Description}");

        var prov = await relayDir.EnsureMailboxProvisionedAsync(relayIdentityId, IdentityId, DeviceId).ConfigureAwait(false);
        if (prov.IsFailure) throw new InvalidOperationException($"EnsureMailboxProvisioned failed: {prov.Error.Code} {prov.Error.Description}");

        var preKeyService = Services.GetRequiredService<IPreKeyMaintenanceService>();
        var target = new MailboxDrainTarget(IdentityId, relayIdentityId, endpoint);
        await preKeyService.EvaluateAsync(target, forced: true).ConfigureAwait(false);
    }

    /// <summary>
    /// Mailbox-application subset of <see cref="LinkRelayAsync(RelayEndpoint, IdentityKey)"/>:
    /// registers the relay, links the identity, and attempts provisioning —
    /// returning the raw <see cref="DomainResult"/> so approval-gated relays can
    /// be asserted on (e.g. <c>RELAY_REGISTRATION_PENDING_APPROVAL</c>,
    /// <c>RELAY_REGISTER_FAILED</c>/ResourceExhausted). Deliberately skips the
    /// prekey publish — pending applicants hold no capability to publish into.
    /// </summary>
    public async Task<DomainResult> ApplyForMailboxAsync(RelayEndpoint endpoint, IdentityKey relaySigningKey)
    {
        var relayIdentityId = RelayRegistration.DeriveRelayIdentityId(relaySigningKey);
        var relayDir = Services.GetRequiredService<IRelayDirectory>();
        var reg = await relayDir.RegisterRemoteRelayAsync(endpoint, relaySigningKey).ConfigureAwait(false);
        if (reg.IsFailure)
        {
            return DomainResult.Failure(reg.Error);
        }

        var link = await relayDir.LinkIdentityAsync(relayIdentityId, IdentityId, DeviceId).ConfigureAwait(false);
        if (link.IsFailure)
        {
            return DomainResult.Failure(link.Error);
        }

        return await relayDir
            .EnsureMailboxProvisionedAsync(relayIdentityId, IdentityId, DeviceId)
            .ConfigureAwait(false);
    }

    /// <summary>Thin <see cref="TestRelayServer"/> overload — forwards its endpoint.</summary>
    public Task<string> CreateInvitationAsync(TestRelayServer relay) =>
        CreateInvitationAsync(relay.Endpoint);

    public async Task<string> CreateInvitationAsync(RelayEndpoint endpoint)
    {
        var invService = Services.GetRequiredService<IPeerInvitationService>();
        var invResult = await invService.CreatePeerInvitationAsync(IdentityId, endpoint).ConfigureAwait(false);
        if (invResult.IsFailure)
        {
            throw new InvalidOperationException($"Create invitation failed: {invResult.Error.Code} {invResult.Error.Description}");
        }
        var codec = Services.GetRequiredService<IPeerInvitationCodec>();
        var encoded = codec.Encode(PeerInvitationPayload.FromDomain(invResult.Value!));
        return encoded;
    }

    public async Task<ChannelId> ConnectWithInvitationAsync(string invitationUri)
    {
        using var scope = Services.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<IOutboundConnectionWorkflow>();
        var codec = scope.ServiceProvider.GetRequiredService<IPeerInvitationCodec>();
        var decoded = codec.Decode(invitationUri);
        if (!decoded.IsSuccess)
        {
            throw new InvalidOperationException($"Decode invitation failed: {decoded.Error.Description}");
        }
        var payload = decoded.Value!;
        var result = await workflow.ConnectAsync(IdentityId, payload, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException($"Connect with invitation failed: {result.Error.Code} {result.Error.Description}");
        }
        return ChannelId.DeterministicForDirect(IdentityId, result.Value!.PeerId, payload.RelayIdentityId);
    }

    public async Task<DomainResult<OutboundConnectionResult>> TryConnectWithInvitationPayloadAsync(
        PeerInvitationPayload payload,
        TimeSpan timeout)
    {
        using var scope = Services.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<IOutboundConnectionWorkflow>();
        return await workflow.ConnectAsync(IdentityId, payload, timeout).ConfigureAwait(false);
    }

    public async Task RotateSignedPreKeyAsync(TestRelayServer relay)
    {
        using var scope = Services.CreateScope();
        var preKeyStore = scope.ServiceProvider.GetRequiredService<IPrivatePreKeyStore>();
        var idKeyStore = scope.ServiceProvider.GetRequiredService<ILocalIdentityKeyStore>();
        var crypto = scope.ServiceProvider.GetRequiredService<ICryptoEngine>();
        var provisioner = scope.ServiceProvider.GetRequiredService<IRelayMailboxProvisioner>();
        var relayDir = scope.ServiceProvider.GetRequiredService<IRelayDirectory>();

        using var idPriv = await idKeyStore.GetIdentityPrivateKeyAsync(IdentityId).ConfigureAwait(false);
        var (spkPriv, spkPub) = crypto.GenerateEphemeralKeyPair();
        try
        {
            var sig = DeviceLinkProof.FromSpan(crypto.SignEd25519(idPriv!.Span, spkPub.Span));
            await preKeyStore.StoreSignedPreKeyAsync(IdentityId, DeviceId.Primary, spkPriv, spkPub, sig).ConfigureAwait(false);
        }
        finally
        {
            spkPriv.Dispose();
        }

        var tokens = (await relayDir.GetMailboxTokensAsync(IdentityId, DeviceId, relay.RelayIdentityId).ConfigureAwait(false)).Value!;
        await provisioner.PublishPreKeyBundleAsync(IdentityId, DeviceId, relay.Endpoint, tokens, 0, 0).ConfigureAwait(false);
    }

    public async Task ApproveContactAsync(PublicIdentityId peerId)
    {
        using var scope = Services.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<IInboundConnectionWorkflow>();
        var result = await workflow.AcceptRequestAsync(IdentityId, peerId).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException($"Approve contact failed: {result.Error.Code} {result.Error.Description}");
        }
    }

    public async Task ForgetPeerAsync(PublicIdentityId peerId)
    {
        using var scope = Services.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<IPeerDeletionWorkflow>();
        var result = await workflow.DeletePeerAsync(IdentityId, peerId).ConfigureAwait(false);
        if (result.IsFailure)
        {
            throw new InvalidOperationException($"DeletePeerAsync failed: {result.Error.Code} {result.Error.Description}");
        }
    }

    public async Task BlockPeerAsync(PublicIdentityId peerId)
    {
        using var scope = Services.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<IPeerDeletionWorkflow>();
        var result = await workflow.BlockPeerAsync(IdentityId, peerId).ConfigureAwait(false);
        if (result.IsFailure)
        {
            throw new InvalidOperationException($"BlockPeerAsync failed: {result.Error.Code} {result.Error.Description}");
        }
    }

    // Via IInboundConnectionWorkflow (not IContactRequestCoordinator): the workflow
    // deletes quarantined pending-handshake envelopes before rejecting — otherwise a
    // later approval's CompletePendingHandshakeAsync iterates the stale envelope too.
    public async Task RejectContactRequestAsync(PublicIdentityId peerId, bool block = false)
    {
        using var scope = Services.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<IInboundConnectionWorkflow>();
        var result = block
            ? await workflow.BlockRequestAsync(IdentityId, peerId).ConfigureAwait(false)
            : await workflow.RejectRequestAsync(IdentityId, peerId).ConfigureAwait(false);
        if (result.IsFailure)
        {
            throw new InvalidOperationException($"{(block ? "Block" : "Reject")}RequestAsync failed: {result.Error.Code} {result.Error.Description}");
        }
    }

    public async Task<PeerContact?> GetPeerContactAsync(PublicIdentityId peerId)
    {
        using var scope = Services.CreateScope();
        var contactRepo = scope.ServiceProvider.GetRequiredService<IPeerContactRepository>();
        return await contactRepo.GetByPeerIdAsync(IdentityId, peerId).ConfigureAwait(false);
    }

    public async Task<DirectChannelStatus?> GetDirectChannelStatusAsync(ChannelId channelId)
    {
        using var scope = Services.CreateScope();
        var channelRepo = scope.ServiceProvider.GetRequiredService<IChannelRepository>();
        var channel = await channelRepo.GetDirectByIdAsync(channelId).ConfigureAwait(false);
        return channel?.Status;
    }

    public async Task<PeerMailboxRoutingCapability?> GetPeerRoutingCapabilityAsync(PublicIdentityId peerId)
    {
        using var scope = Services.CreateScope();
        var routingRepo = scope.ServiceProvider.GetRequiredService<IPeerMailboxRoutingRepository>();
        return await routingRepo.GetByPeerIdAsync(IdentityId, peerId).ConfigureAwait(false);
    }

    /// <summary>
    /// Polls until the share-back-driven <see cref="PeerMailboxRoutingCapability"/> row
    /// appears — capability repopulation is dispatched after channel activation, so an
    /// instant read races the async write.
    /// </summary>
    public async Task<PeerMailboxRoutingCapability> WaitForPeerRoutingCapabilityAsync(PublicIdentityId peerId, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        while (!cts.IsCancellationRequested)
        {
            var capability = await GetPeerRoutingCapabilityAsync(peerId).ConfigureAwait(false);
            if (capability != null)
            {
                return capability;
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(cts.Token).ConfigureAwait(false)) break;
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        throw new TimeoutException($"Timed out waiting for peer routing capability for {peerId.Value}.");
    }

    public async Task<DirectRatchetSessionRecord?> GetRatchetSessionRecordAsync(PublicIdentityId peerId, PublicIdentityId relayIdentityId)
    {
        using var scope = Services.CreateScope();
        var sessionRepo = scope.ServiceProvider.GetRequiredService<IRatchetSessionRepository>();
        return await sessionRepo.GetRecordAsync(IdentityId, DeviceId, peerId, DeviceId.Primary, relayIdentityId).ConfigureAwait(false);
    }

    public async Task<int> GetPendingHandshakeCountAsync(PublicIdentityId peerId)
    {
        using var scope = Services.CreateScope();
        var pendingRepo = scope.ServiceProvider.GetRequiredService<IPendingHandshakeRepository>();
        return (await pendingRepo.GetPendingHandshakesAsync(IdentityId, peerId).ConfigureAwait(false)).Count;
    }

    public async Task<ContactState> WaitForContactStateAsync(PublicIdentityId peerId, ContactState target, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        while (!cts.IsCancellationRequested)
        {
            using var scope = Services.CreateScope();
            var contactRepo = scope.ServiceProvider.GetRequiredService<IPeerContactRepository>();
            var contact = await contactRepo.GetByPeerIdAsync(IdentityId, peerId).ConfigureAwait(false);
            if (contact != null && contact.State == target)
            {
                return contact.State;
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(cts.Token).ConfigureAwait(false)) break;
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        throw new TimeoutException($"Timed out waiting for contact {peerId.Value} to reach {target}.");
    }

    public async Task AssertPeerForgottenAsync(PublicIdentityId peerId, PublicIdentityId relayIdentityId)
    {
        using var scope = Services.CreateScope();
        var contactRepo = scope.ServiceProvider.GetRequiredService<IPeerContactRepository>();
        var channelRepo = scope.ServiceProvider.GetRequiredService<IChannelRepository>();
        var sessionRepo = scope.ServiceProvider.GetRequiredService<IRatchetSessionRepository>();
        var routingRepo = scope.ServiceProvider.GetRequiredService<IPeerMailboxRoutingRepository>();
        var deviceStore = scope.ServiceProvider.GetRequiredService<IPeerDeviceRegistrationStore>();
        var pinStore = scope.ServiceProvider.GetRequiredService<IPeerIdentityKeyPinStore>();

        (await contactRepo.GetByPeerIdAsync(IdentityId, peerId).ConfigureAwait(false))
            .Should().BeNull("forget deletes the PeerContact row");
        (await channelRepo.GetDirectByPeerAsync(IdentityId, peerId).ConfigureAwait(false))
            .Should().BeNull("forget deletes the DirectChannel row");
        (await sessionRepo.GetRecordAsync(IdentityId, DeviceId, peerId, DeviceId.Primary, relayIdentityId).ConfigureAwait(false))
            .Should().BeNull("forget deletes the ratchet session record");
        (await routingRepo.GetByPeerIdAsync(IdentityId, peerId).ConfigureAwait(false))
            .Should().BeNull("forget deletes the peer mailbox routing capability");
        (await deviceStore.GetDeviceMapAsync(IdentityId, peerId, relayIdentityId).ConfigureAwait(false))
            .Should().BeEmpty("forget deletes peer device registrations");
        (await pinStore.GetPinnedKeyAsync(IdentityId, peerId).ConfigureAwait(false))
            .Should().NotBeNull("identity key pins are retained so a re-added contact cannot silently swap keys");
    }

    public async Task SendProfileCapabilityAsync(ChannelId channelId, PublicIdentityId recipientId)
    {
        using var scope = Services.CreateScope();
        var chatService = scope.ServiceProvider.GetRequiredService<IChatService>();
        var idKeyStore = scope.ServiceProvider.GetRequiredService<ILocalIdentityKeyStore>();
        var relayDir = scope.ServiceProvider.GetRequiredService<IRelayDirectory>();
        var channelRepo = scope.ServiceProvider.GetRequiredService<IChannelRepository>();

        var directChannel = await channelRepo.GetDirectByIdAsync(channelId).ConfigureAwait(false);
        var relayEndpoint = directChannel?.RelayEndpoint;
        if (relayEndpoint == null)
        {
            throw new InvalidOperationException("Channel has no RelayEndpoint.");
        }

        var relayList = await relayDir.ListAsync().ConfigureAwait(false);
        var matchingRelay = relayList.FirstOrDefault(r => r.Endpoint == relayEndpoint);
        if (matchingRelay == null)
        {
            throw new InvalidOperationException($"No linked relay matches endpoint {relayEndpoint.Value}");
        }

        var triadResult = await relayDir.GetMailboxTokensAsync(IdentityId, DeviceId, matchingRelay.RelayIdentityId).ConfigureAwait(false);
        if (triadResult.IsFailure)
        {
            throw new InvalidOperationException($"Failed to get mailbox tokens: {triadResult.Error.Description}");
        }

        var profileKey = await idKeyStore.GetProfileKeyAsync(IdentityId).ConfigureAwait(false);
        var pubKey = await idKeyStore.GetIdentityPublicKeyAsync(IdentityId).ConfigureAwait(false);
        var cryptoEngine = scope.ServiceProvider.GetRequiredService<ICryptoEngine>();
        var blindedLocator = BlindedProfileLocator.Derive(pubKey!, profileKey!, cryptoEngine);

        var cmd = new ShareProfileCapabilityCommand(
            channelId,
            IdentityId,
            recipientId,
            DeviceId.Primary,
            profileKey!,
            blindedLocator,
            1u,
            PluginDeliveryRoute.RelayedOneToOne,
            AuthorPublicKey: pubKey,
            SourceEndpoint: relayEndpoint.Value,
            SourceType: ProfileSourceType.Relay);

        var shareResult = await chatService.ShareProfileCapabilityAsync(cmd).ConfigureAwait(false);
        if (!shareResult.IsSuccess)
        {
            throw new InvalidOperationException($"Share profile capability failed: {shareResult.Error.Code} {shareResult.Error.Description}");
        }
    }

    public async Task<PayloadId> SendChatAsync(ChannelId channelId, string text, PublicIdentityId? recipientId = null)
    {
        using var scope = Services.CreateScope();
        var chatService = scope.ServiceProvider.GetRequiredService<IChatService>();
        var channelRepo = scope.ServiceProvider.GetRequiredService<IChannelRepository>();
        var directChannel = await channelRepo.GetDirectByIdAsync(channelId).ConfigureAwait(false);
        var targetPeerId = recipientId ?? directChannel?.RemotePeerId;
        var cmd = new SendMessageCommand(
            channelId,
            IdentityId,
            targetPeerId,
            DeviceId.Primary,
            directChannel != null ? PluginDeliveryRoute.RelayedOneToOne : PluginDeliveryRoute.RelayedGroup,
            text);

        var result = await chatService.SendMessageAsync(cmd).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException($"Send chat message failed: {result.Error.Code} {result.Error.Description}");
        }

        return result.Value;
    }

    public async Task<ChannelId> CreateGroupAsync(TestRelayServer relay, string groupName, IReadOnlyList<TestPersonaNode> members)
    {
        using var scope = Services.CreateScope();
        var lifecycleService = scope.ServiceProvider.GetRequiredService<IGroupLifecycleService>();
        var inviteeIds = members
            .Where(member => member.IdentityId != IdentityId)
            .Select(member => member.IdentityId)
            .ToArray();

        var result = await lifecycleService.CreateGroupAsync(
            new CreateGroupCommand(IdentityId, groupName, relay.Endpoint, inviteeIds)).ConfigureAwait(false);
        if (result.IsFailure)
        {
            throw new InvalidOperationException($"Create group failed: {result.Error!.Code} {result.Error.Description}");
        }

        return result.Value!;
    }

    public async Task AcceptGroupInvitationAsync(ChannelId channelId, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        while (!cts.IsCancellationRequested)
        {
            using var scope = Services.CreateScope();
            var invitationRepo = scope.ServiceProvider.GetRequiredService<IGroupInvitationRepository>();
            var pendingInvitations = await invitationRepo.GetAllPendingAsync().ConfigureAwait(false);
            var invitation = pendingInvitations.FirstOrDefault(i => i.TargetGroupChannelId == channelId);
            if (invitation != null)
            {
                var lifecycleService = scope.ServiceProvider.GetRequiredService<IGroupLifecycleService>();
                var acceptResult = await lifecycleService.AcceptGroupInvitationAsync(
                    new AcceptGroupInvitationCommand(invitation.InvitationId, IdentityId)).ConfigureAwait(false);
                if (acceptResult.IsFailure)
                {
                    throw new InvalidOperationException(
                        $"Accept group invitation failed for {DisplayName}: {acceptResult.Error!.Code} {acceptResult.Error.Description}");
                }

                return;
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(cts.Token).ConfigureAwait(false)) break;
            }
            catch (OperationCanceledException) { break; }
        }

        throw new TimeoutException($"Timed out waiting for a pending group invitation for channel {channelId.Value} on {DisplayName}.");
    }

    public async Task<EpochNumber> WaitForGroupMembershipAsync(
        ChannelId channelId,
        IReadOnlyCollection<PublicIdentityId> expectedActiveMemberIds,
        TimeSpan timeout,
        EpochNumber? minimumEpoch = null)
    {
        using var cts = new CancellationTokenSource(timeout);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        var expectedIds = expectedActiveMemberIds.ToHashSet();
        string lastObserved = "group not present";

        while (!cts.IsCancellationRequested)
        {
            using var scope = Services.CreateScope();
            var channelRepo = scope.ServiceProvider.GetRequiredService<IChannelRepository>();
            var group = await channelRepo.GetGroupByIdAsync(channelId).ConfigureAwait(false);
            if (group != null)
            {
                var activeIds = group.ActiveMembers.Select(member => member.Id).ToHashSet();
                lastObserved = $"epoch {group.CurrentEpoch.Value}, active members [{string.Join(", ", activeIds.Select(id => id.Value))}]";
                var membershipConverged = activeIds.SetEquals(expectedIds);
                var epochConverged = !minimumEpoch.HasValue || group.CurrentEpoch.Value >= minimumEpoch.Value.Value;
                if (membershipConverged && epochConverged)
                {
                    return group.CurrentEpoch;
                }
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(cts.Token).ConfigureAwait(false)) break;
            }
            catch (OperationCanceledException) { break; }
        }

        var expectedDescription = string.Join(", ", expectedIds.Select(id => id.Value));
        var epochDescription = minimumEpoch.HasValue ? $" and epoch >= {minimumEpoch.Value.Value}" : string.Empty;
        throw new TimeoutException(
            $"Timed out waiting for group {channelId.Value} on {DisplayName} to converge to active members [{expectedDescription}]{epochDescription}. Last observed: {lastObserved}.");
    }

    public async Task WaitForOutboxRetryAsync(TimeSpan timeout, int minRetryCount = 1)
    {
        using var cts = new CancellationTokenSource(timeout);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        while (!cts.IsCancellationRequested)
        {
            using var scope = Services.CreateScope();
            var outboxRepo = scope.ServiceProvider.GetRequiredService<IOutboxRepository>();
            var jobs = await outboxRepo.GetPendingJobsForOwnerAsync(IdentityId, cts.Token).ConfigureAwait(false);
            if (jobs.Any(j => j.RetryCount >= minRetryCount))
            {
                return;
            }
            try
            {
                if (!await timer.WaitForNextTickAsync(cts.Token).ConfigureAwait(false)) break;
            }
            catch (OperationCanceledException) { break; }
        }
        throw new TimeoutException($"Timed out waiting for outbox retry count >= {minRetryCount}");
    }

    public async Task EvictGroupMemberAsync(ChannelId channelId, TestPersonaNode memberToEvict)
    {
        using var scope = Services.CreateScope();
        var lifecycleService = scope.ServiceProvider.GetRequiredService<IGroupLifecycleService>();
        var result = await lifecycleService.EvictGroupMemberAsync(
            new EvictGroupMemberCommand(channelId, IdentityId, memberToEvict.IdentityId)).ConfigureAwait(false);
        if (result.IsFailure)
        {
            throw new InvalidOperationException($"Evict group member failed: {result.Error!.Code} {result.Error.Description}");
        }
    }

    public async Task<ChatMessageReceivedEvent> WaitForMessageAsync(ChannelId channelId, string expectedText, TimeSpan timeout)
    {
        var chatRepo = Services.GetRequiredService<IChatMessageRepository>();
        var existing = await chatRepo.GetByChannelIdAsync(channelId).ConfigureAwait(false);
        var match = existing.FirstOrDefault(m => m.Content == expectedText);
        if (match != null)
        {
            return new ChatMessageReceivedEvent(channelId, match.AuthorId, match.Content ?? string.Empty, DateTimeOffset.UtcNow);
        }

        var tcs = new TaskCompletionSource<ChatMessageReceivedEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = new CancellationTokenSource(timeout);
        cts.Token.Register(() => tcs.TrySetException(new TimeoutException($"Timed out waiting for message '{expectedText}'.")));

        var subscriber = Services.GetRequiredService<IEventSubscriber>();
        using var sub = subscriber.Subscribe<ChatMessageReceivedEvent>((evt, _) =>
        {
            if (evt.ChannelId == channelId && evt.Plaintext == expectedText)
            {
                tcs.TrySetResult(evt);
            }
            return ValueTask.CompletedTask;
        });

        // Re-check after subscribing
        existing = await chatRepo.GetByChannelIdAsync(channelId).ConfigureAwait(false);
        match = existing.FirstOrDefault(m => m.Content == expectedText);
        if (match != null)
        {
            return new ChatMessageReceivedEvent(channelId, match.AuthorId, match.Content ?? string.Empty, DateTimeOffset.UtcNow);
        }

        return await tcs.Task.ConfigureAwait(false);
    }

    public async Task<InboundContactRequestReceivedEvent> WaitForInboundContactRequestAsync(TimeSpan timeout, PublicIdentityId? peerId = null)
    {
        using var cts = new CancellationTokenSource(timeout);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        var tcs = new TaskCompletionSource<InboundContactRequestReceivedEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        cts.Token.Register(() => tcs.TrySetException(new TimeoutException($"Timed out waiting for inbound contact request from {peerId?.Value}")));

        var subscriber = Services.GetRequiredService<IEventSubscriber>();
        using var sub = subscriber.Subscribe<InboundContactRequestReceivedEvent>((evt, _) =>
        {
            if (evt.OwnerIdentityId == IdentityId && (peerId == null || evt.RemotePeerId == peerId))
            {
                tcs.TrySetResult(evt);
            }
            return ValueTask.CompletedTask;
        });

        while (!tcs.Task.IsCompleted && !cts.IsCancellationRequested)
        {
            using var scope = Services.CreateScope();
            var contactRepo = scope.ServiceProvider.GetRequiredService<IPeerContactRepository>();
            var allContacts = await contactRepo.GetAllForOwnerAsync(IdentityId).ConfigureAwait(false);
            var pending = allContacts.FirstOrDefault(c => c.State == ContactState.PendingApproval && (peerId == null || c.RemotePeerId == peerId));
            if (pending != null)
            {
                return new InboundContactRequestReceivedEvent
                {
                    OwnerIdentityId = IdentityId,
                    RemotePeerId = pending.RemotePeerId,
                    PrimaryPublicKey = pending.PrimaryPublicKey!
                };
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(cts.Token).ConfigureAwait(false)) break;
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        return await tcs.Task.ConfigureAwait(false);
    }

    public async Task<DirectChannelStatus> WaitForChannelStatusAsync(ChannelId channelId, DirectChannelStatus targetStatus, TimeSpan timeout)
    {
        var channelRepo = Services.GetRequiredService<IChannelRepository>();
        var current = await channelRepo.GetDirectByIdAsync(channelId).ConfigureAwait(false);
        if (current != null && current.Status == targetStatus)
        {
            return current.Status;
        }

        var tcs = new TaskCompletionSource<DirectChannelStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = new CancellationTokenSource(timeout);
        cts.Token.Register(() => tcs.TrySetCanceled());

        var subscriber = Services.GetRequiredService<IEventSubscriber>();
        using var sub1 = subscriber.Subscribe<DirectChannelActivatedEvent>((evt, _) =>
        {
            if (evt.ChannelId == channelId && targetStatus == DirectChannelStatus.Active)
            {
                tcs.TrySetResult(DirectChannelStatus.Active);
            }
            return ValueTask.CompletedTask;
        });
        using var sub2 = subscriber.Subscribe<DirectChannelCreatedEvent>((evt, _) =>
        {
            if (evt.ChannelId == channelId && evt.Status == targetStatus)
            {
                tcs.TrySetResult(evt.Status);
            }
            return ValueTask.CompletedTask;
        });

        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        while (!tcs.Task.IsCompleted && !cts.IsCancellationRequested)
        {
            current = await channelRepo.GetDirectByIdAsync(channelId).ConfigureAwait(false);
            if (current != null && current.Status == targetStatus)
            {
                tcs.TrySetResult(current.Status);
                break;
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(cts.Token).ConfigureAwait(false)) break;
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        return await tcs.Task.ConfigureAwait(false);
    }

    public async Task<IntroductionConsentId> RequestIntroductionConsentAsync(
        ChannelId channelId,
        PublicIdentityId candidatePeerId,
        string candidateDisplayName,
        ChannelId? forwardChannelId = null,
        string? note = null)
    {
        using var scope = Services.CreateScope();
        var chatService = scope.ServiceProvider.GetRequiredService<IChatService>();
        var cmd = new RequestIntroductionConsentCommand(
            channelId,
            IdentityId,
            candidatePeerId,
            candidateDisplayName,
            forwardChannelId,
            note);
        var result = await chatService.RequestIntroductionConsentAsync(cmd).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException($"RequestIntroductionConsent failed: {result.Error.Code} {result.Error.Description}");
        }
        return result.Value;
    }

    public async Task<IntroductionConsentRequestedApplicationEvent> WaitForInboundIntroductionConsentRequestAsync(
        TimeSpan timeout,
        PublicIdentityId? requesterId = null)
    {
        var tcs = new TaskCompletionSource<IntroductionConsentRequestedApplicationEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = new CancellationTokenSource(timeout);
        cts.Token.Register(() => tcs.TrySetException(new TimeoutException($"Timed out waiting for inbound introduction consent request from {requesterId?.Value}.")));

        var subscriber = Services.GetRequiredService<IEventSubscriber>();
        using var sub = subscriber.Subscribe<IntroductionConsentRequestedApplicationEvent>((evt, _) =>
        {
            if (requesterId == null || evt.RequesterPeerId == requesterId)
            {
                tcs.TrySetResult(evt);
            }
            return ValueTask.CompletedTask;
        });

        using (var scope = Services.CreateScope())
        {
            var repo = scope.ServiceProvider.GetRequiredService<IPeerIntroductionConsentRepository>();
            var pending = await repo.GetPendingInboundRequestsAsync(IdentityId).ConfigureAwait(false);
            var match = pending.FirstOrDefault(p => requesterId == null || p.RemotePeerId == requesterId);
            if (match != null)
            {
                return new IntroductionConsentRequestedApplicationEvent(
                    match.RequestId,
                    match.ChannelId,
                    match.RemotePeerId,
                    match.CandidatePeerId,
                    match.CandidateDisplayName,
                    match.Note,
                    match.CreatedAtUtc);
            }
        }

        return await tcs.Task.ConfigureAwait(false);
    }

    public async Task RespondToIntroductionConsentAsync(
        IntroductionConsentId requestId,
        bool allow,
        string? declineReason = null)
    {
        using var scope = Services.CreateScope();
        var chatService = scope.ServiceProvider.GetRequiredService<IChatService>();
        var cmd = new RespondToIntroductionConsentCommand(requestId, allow, declineReason);
        var result = await chatService.RespondToIntroductionConsentAsync(cmd).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException($"RespondToIntroductionConsent failed: {result.Error.Code} {result.Error.Description}");
        }
    }

    public async Task<IntroductionConsentResolvedApplicationEvent> WaitForIntroductionConsentResponseAsync(
        TimeSpan timeout,
        IntroductionConsentId? requestId = null)
    {
        var tcs = new TaskCompletionSource<IntroductionConsentResolvedApplicationEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = new CancellationTokenSource(timeout);
        cts.Token.Register(() => tcs.TrySetException(new TimeoutException($"Timed out waiting for introduction consent response for request {requestId}.")));

        var subscriber = Services.GetRequiredService<IEventSubscriber>();
        using var sub = subscriber.Subscribe<IntroductionConsentResolvedApplicationEvent>((evt, _) =>
        {
            if (requestId == null || evt.RequestId == requestId)
            {
                tcs.TrySetResult(evt);
            }
            return ValueTask.CompletedTask;
        });

        if (requestId != null)
        {
            using var scope = Services.CreateScope();
            var repo = scope.ServiceProvider.GetRequiredService<IPeerIntroductionConsentRepository>();
            var existing = await repo.GetByIdAsync(requestId.Value).ConfigureAwait(false);
            if (existing != null && existing.Status != IntroductionStatus.Pending)
            {
                return new IntroductionConsentResolvedApplicationEvent(
                    existing.RequestId,
                    existing.ChannelId,
                    existing.RemotePeerId,
                    existing.Status == IntroductionStatus.Allowed || existing.Status == IntroductionStatus.Forwarded,
                    existing.Note,
                    existing.Invitation,
                    existing.RespondedAtUtc ?? existing.CreatedAtUtc);
            }
        }

        return await tcs.Task.ConfigureAwait(false);
    }

    public async Task<PeerIntroductionCardReceivedApplicationEvent> WaitForPeerIntroductionCardAsync(
        TimeSpan timeout,
        PublicIdentityId? introducerPeerId = null)
    {
        var tcs = new TaskCompletionSource<PeerIntroductionCardReceivedApplicationEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = new CancellationTokenSource(timeout);
        cts.Token.Register(() => tcs.TrySetException(new TimeoutException($"Timed out waiting for peer introduction card from {introducerPeerId?.Value}.")));

        var subscriber = Services.GetRequiredService<IEventSubscriber>();
        using var sub = subscriber.Subscribe<PeerIntroductionCardReceivedApplicationEvent>((evt, _) =>
        {
            if (introducerPeerId == null || evt.IntroducerPeerId == introducerPeerId)
            {
                tcs.TrySetResult(evt);
            }
            return ValueTask.CompletedTask;
        });

        using (var scope = Services.CreateScope())
        {
            var repo = scope.ServiceProvider.GetRequiredService<IPeerIntroductionConsentRepository>();
            var all = await repo.GetAllAsync(IdentityId).ConfigureAwait(false);
            var match = all.FirstOrDefault(c => c.Direction == IntroductionDirection.InboundCard &&
                                                (introducerPeerId == null || c.RemotePeerId == introducerPeerId) &&
                                                c.Invitation != null);
            if (match != null)
            {
                return new PeerIntroductionCardReceivedApplicationEvent(
                    match.RequestId,
                    match.ChannelId,
                    match.RemotePeerId,
                    match.CandidatePeerId,
                    match.CandidateDisplayName,
                    match.Invitation!,
                    match.Note,
                    match.CreatedAtUtc);
            }
        }

        return await tcs.Task.ConfigureAwait(false);
    }

    public async Task ForwardIntroductionCardAsync(
        IntroductionConsentId requestId,
        ChannelId forwardChannelId,
        string? note = null)
    {
        using var scope = Services.CreateScope();
        var chatService = scope.ServiceProvider.GetRequiredService<IChatService>();
        var cmd = new ForwardIntroductionCardCommand(requestId, forwardChannelId, note);
        var result = await chatService.ForwardIntroductionCardAsync(cmd).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException($"ForwardIntroductionCard failed: {result.Error.Code} {result.Error.Description}");
        }
    }

    public async Task AcceptPeerIntroductionCardAsync(IntroductionConsentId requestId)
    {
        using var scope = Services.CreateScope();
        var chatService = scope.ServiceProvider.GetRequiredService<IChatService>();
        var cmd = new AcceptPeerIntroductionCardCommand(requestId, IdentityId);
        var result = await chatService.AcceptPeerIntroductionCardAsync(cmd).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException($"AcceptPeerIntroductionCard failed: {result.Error.Code} {result.Error.Description}");
        }
    }

    public async Task<IReadOnlyList<PeerIntroductionConsent>> GetIntroductionConsentsAsync()
    {
        using var scope = Services.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IPeerIntroductionConsentRepository>();
        return await repo.GetAllAsync(IdentityId).ConfigureAwait(false);
    }

    public async Task SetContactNicknameAsync(PublicIdentityId peerId, string nickname)
    {
        using var scope = Services.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IPeerContactRepository>();
        var contact = await repo.GetByPeerIdAsync(IdentityId, peerId).ConfigureAwait(false);
        if (contact != null)
        {
            var nick = ContactNickname.Create(nickname, peerId);
            contact.SetNickname(nick);
            await repo.SaveAsync(contact).ConfigureAwait(false);
        }
    }

    public async Task StopDrainAsync()
    {
        _drainCts.Cancel();
        if (_drainLoopTask != null)
        {
            try
            {
                await _drainLoopTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception) { }
        }
    }

    public async Task ResumeDrainAsync()
    {
        _drainCts = new CancellationTokenSource();
        var scheduler = Services.GetRequiredService<DrainScheduler>();
        _drainLoopTask = Task.Run(() => scheduler.RunAsync(_drainCts.Token));

        var publisher = Services.GetRequiredService<IEventPublisher>();
        await publisher.PublishAsync(new PersonaActivatedEvent(IdentityId)).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await StopDrainAsync().ConfigureAwait(false);

        var fileTransferRuntime = Services.GetService<ITransferSessionRuntime>();
        if (fileTransferRuntime != null)
        {
            try
            {
                await fileTransferRuntime.DisposeAsync().ConfigureAwait(false);
            }
            catch { }
        }

        foreach (var svc in _hostedServices)
        {
            try
            {
                await svc.StopAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch { }
        }

        await _serviceProvider.DisposeAsync().ConfigureAwait(false);
        if (_keeperConnection != null)
        {
            await _keeperConnection.DisposeAsync().ConfigureAwait(false);
        }
        _masterKeyHandle.Dispose();
        if (!string.IsNullOrWhiteSpace(_ephemeralBlobDir) && Directory.Exists(_ephemeralBlobDir))
        {
            try
            {
                Directory.Delete(_ephemeralBlobDir, recursive: true);
            }
            catch { }
        }
    }

    private sealed class NotifyingChatMessageRepository : IChatMessageRepository
    {
        private readonly IChatMessageRepository _inner;
        private readonly IEventPublisher _eventPublisher;

        public NotifyingChatMessageRepository(IChatMessageRepository inner, IEventPublisher eventPublisher)
        {
            _inner = inner;
            _eventPublisher = eventPublisher;
        }

        public async Task AddAsync(ChatMessage record, CancellationToken ct = default)
        {
            await _inner.AddAsync(record, ct).ConfigureAwait(false);
            Console.WriteLine($"[CHAT_RECEIVED] Channel={record.ChannelId.Value}, Author={record.AuthorId.Value}, Content='{record.Content}'");
            await _eventPublisher.PublishAsync(
                new ChatMessageReceivedEvent(record.ChannelId, record.AuthorId, record.Content ?? string.Empty, DateTimeOffset.UtcNow),
                ct).ConfigureAwait(false);
        }

        public Task<ChatMessage?> GetByIdAsync(PayloadId id, CancellationToken ct = default) => _inner.GetByIdAsync(id, ct);
        public Task<IReadOnlyList<ChatMessage>> GetByChannelIdAsync(ChannelId channelId, CancellationToken ct = default) => _inner.GetByChannelIdAsync(channelId, ct);
        public Task UpdateAsync(ChatMessage record, CancellationToken ct = default) => _inner.UpdateAsync(record, ct);
        public Task<int> PurgeExpiredMessagesAsync(ulong currentTimestampUnixMs, CancellationToken ct = default) => _inner.PurgeExpiredMessagesAsync(currentTimestampUnixMs, ct);
    }

    private sealed class DirectIceBlockingTransportDecorator : ITransferPeerTransport
    {
        private readonly ITransferPeerTransport _inner;

        public DirectIceBlockingTransportDecorator(ITransferPeerTransport inner)
        {
            _inner = inner;
        }

        public int ActiveConnectionCount => _inner.ActiveConnectionCount;

        public ValueTask<ITransferPeerConnection> CreateDirectConnectionAsync(
            DirectPeerConnectionOptions options,
            CancellationToken ct = default) =>
            ValueTask.FromException<ITransferPeerConnection>(
                new TransferTransportException(
                    TransferTransportErrorCodes.DirectNatTraversalFailed,
                    "Simulated symmetric NAT / UDP-blocked direct ICE failure."));

        public ValueTask<ITransferDataChannel> OpenRelayedPipeChannelAsync(
            RelayedPipeConnectionOptions options,
            CancellationToken ct = default) =>
            _inner.OpenRelayedPipeChannelAsync(options, ct);

        public ValueTask CloseSessionConnectionsAsync(
            Percolator.Apps.FileTransfer.Domain.TransferNegotiation.TransferSessionId sessionId,
            CancellationToken ct = default) =>
            _inner.CloseSessionConnectionsAsync(sessionId, ct);

        public ValueTask CloseAllConnectionsAsync(CancellationToken ct = default) =>
            _inner.CloseAllConnectionsAsync(ct);

        public ValueTask DisposeAsync() => _inner.DisposeAsync();
    }
}
