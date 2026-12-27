namespace Percolator.Infrastructure.Tests.Persistence;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Tests.Persistence.TestSupport;

[TestFixture]
public sealed class SqliteRelayMailboxCapabilityStoreTests
{
    private sealed class MutableDateTimeProvider : IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);
    }

    private SqliteTestDb _testDb = null!;
    private MutableDateTimeProvider _timeProvider = null!;
    private SqliteRelayMailboxCapabilityStore _store = null!;

    [SetUp]
    public void SetUp()
    {
        _testDb = new SqliteTestDb();
        _timeProvider = new MutableDateTimeProvider();
        _store = new SqliteRelayMailboxCapabilityStore(_testDb.ContextFactory, _timeProvider,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<SqliteRelayMailboxCapabilityStore>.Instance);
    }

    [TearDown]
    public void TearDown()
    {
        _testDb.Dispose();
    }

    private static byte[] RandomBytes(int length)
    {
        var bytes = new byte[length];
        RandomNumberGenerator.Fill(bytes);
        return bytes;
    }

    private static RelayQueuedEnvelopeRecord Envelope(string queueId, byte payloadByte) => new(
        MailboxQueueId.Parse(queueId),
        new byte[] { payloadByte },
        DateTimeOffset.UtcNow);

    [Test]
    public async Task Register_StatePersistsAcrossStoreInstances()
    {
        var routingToken = new RelayDeviceAccountId(Percolator.Domain.Identities.PublicIdentityId.New(), Percolator.Domain.Identities.ValueObjects.DeviceId.Primary);
        var deliveryToken = DeliveryToken.FromSpan(RandomBytes(16));
        var drainToken = DrainToken.GenerateRandom();

        await _store.RegisterVerifiedAsync(routingToken, deliveryToken, drainToken);

        // A new store instance over a fresh DbContext simulates a process restart.
        var restartedStore = new SqliteRelayMailboxCapabilityStore(_testDb.ContextFactory, _timeProvider,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<SqliteRelayMailboxCapabilityStore>.Instance);

        (await restartedStore.VerifyDrainTokenAsync(routingToken, drainToken)).Should().BeTrue();
        (await restartedStore.VerifyDeliveryTokenAsync(routingToken, deliveryToken)).Should().BeTrue();

        var stored = await restartedStore.GetDrainTokenAsync(routingToken);
        stored.Should().NotBeNull();
        stored!.Span.ToArray().Should().Equal(drainToken.Span.ToArray());
    }

    [Test]
    public async Task RegisterVerifiedAsync_WrongDrainTokenOnExistingMailbox_ReturnsOwnershipMismatch()
    {
        var routingToken = new RelayDeviceAccountId(Percolator.Domain.Identities.PublicIdentityId.New(), Percolator.Domain.Identities.ValueObjects.DeviceId.Primary);
        var drainToken = DrainToken.GenerateRandom();
        await _store.RegisterVerifiedAsync(routingToken, DeliveryToken.FromSpan(RandomBytes(16)), drainToken);

        var result = await _store.RegisterVerifiedAsync(routingToken, DeliveryToken.FromSpan(RandomBytes(16)), DrainToken.GenerateRandom());

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("MAILBOX_OWNERSHIP_MISMATCH");

        // Original mailbox is untouched.
        (await _store.VerifyDrainTokenAsync(routingToken, drainToken)).Should().BeTrue();
    }

    [Test]
    public async Task RegisterVerifiedAsync_ExistingDrainToken_RotatesTokens()
    {
        var routingToken = new RelayDeviceAccountId(Percolator.Domain.Identities.PublicIdentityId.New(), Percolator.Domain.Identities.ValueObjects.DeviceId.Primary);
        var deliveryToken1 = DeliveryToken.FromSpan(RandomBytes(16));
        var drainToken1 = DrainToken.GenerateRandom();
        var deliveryToken2 = DeliveryToken.FromSpan(RandomBytes(16));
        var drainToken2 = DrainToken.GenerateRandom();

        await _store.RegisterVerifiedAsync(routingToken, deliveryToken1, drainToken1);

        var rotated = await _store.RegisterVerifiedAsync(
            routingToken, deliveryToken2, drainToken2, existingDrainToken: drainToken1);

        rotated.IsSuccess.Should().BeTrue();
        (await _store.VerifyDrainTokenAsync(routingToken, drainToken2)).Should().BeTrue();
        (await _store.VerifyDrainTokenAsync(routingToken, drainToken1)).Should().BeFalse();
        (await _store.VerifyDeliveryTokenAsync(routingToken, deliveryToken2)).Should().BeTrue();
    }

    [Test]
    public async Task VerifyDeliveryTokenAsync_HonoursAuthorizedTokenRing_WithCapTen()
    {
        var routingToken = new RelayDeviceAccountId(Percolator.Domain.Identities.PublicIdentityId.New(), Percolator.Domain.Identities.ValueObjects.DeviceId.Primary);
        var drainToken = DrainToken.GenerateRandom();
        var deliveryTokens = Enumerable.Range(0, 12).Select(_ => DeliveryToken.FromSpan(RandomBytes(16))).ToArray();

        foreach (var token in deliveryTokens)
        {
            await _store.RegisterVerifiedAsync(routingToken, token, drainToken);
        }

        // The two oldest authorized tokens fell out of the ring; the newest ten remain valid.
        (await _store.VerifyDeliveryTokenAsync(routingToken, deliveryTokens[0])).Should().BeFalse();
        (await _store.VerifyDeliveryTokenAsync(routingToken, deliveryTokens[1])).Should().BeFalse();
        for (int i = 2; i < deliveryTokens.Length; i++)
        {
            (await _store.VerifyDeliveryTokenAsync(routingToken, deliveryTokens[i])).Should().BeTrue($"token {i} should remain authorized");
        }
    }

    [Test]
    public async Task EnqueueGetPurgeAck_EnvelopeLifecycle_PersistsAcrossInstances()
    {
        var routingToken = new RelayDeviceAccountId(Percolator.Domain.Identities.PublicIdentityId.New(), Percolator.Domain.Identities.ValueObjects.DeviceId.Primary);
        await _store.RegisterAsync(routingToken, DeliveryToken.FromSpan(RandomBytes(16)), DrainToken.GenerateRandom());

        var first = Envelope("q-1", 0x11);
        var second = Envelope("q-2", 0x22);
        await _store.EnqueueEnvelopeAsync(routingToken, first);
        await _store.EnqueueEnvelopeAsync(routingToken, second);

        var restartedStore = new SqliteRelayMailboxCapabilityStore(_testDb.ContextFactory, _timeProvider,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<SqliteRelayMailboxCapabilityStore>.Instance);
        var held = await restartedStore.GetEnvelopesAsync(routingToken);
        held.Select(e => e.QueueId.Value).Should().Equal("q-1", "q-2");
        held[0].EnvelopePayload.ToArray().Should().Equal(first.EnvelopePayload.ToArray());

        (await restartedStore.AcknowledgeEnvelopeAsync(routingToken, MailboxQueueId.Parse("q-1"))).Should().BeTrue();
        (await restartedStore.GetEnvelopesAsync(routingToken)).Select(e => e.QueueId.Value).Should().Equal("q-2");

        // Purge deletes without materializing payloads and returns the removed count.
        (await restartedStore.PurgeMailboxAsync(routingToken)).Should().Be(1);
        (await restartedStore.GetEnvelopesAsync(routingToken)).Should().BeEmpty();
        (await restartedStore.PurgeMailboxAsync(routingToken)).Should().Be(0);
    }

    [Test]
    public async Task AcknowledgeEnvelopeAsync_UnknownQueueId_ReturnsFalse()
    {
        var routingToken = new RelayDeviceAccountId(Percolator.Domain.Identities.PublicIdentityId.New(), Percolator.Domain.Identities.ValueObjects.DeviceId.Primary);
        await _store.RegisterAsync(routingToken, DeliveryToken.FromSpan(RandomBytes(16)), DrainToken.GenerateRandom());

        (await _store.AcknowledgeEnvelopeAsync(routingToken, MailboxQueueId.Parse("missing"))).Should().BeFalse();
    }

    [Test]
    public async Task SubscribeMailbox_Enqueue_NotifiesSubscribers()
    {
        var routingToken = new RelayDeviceAccountId(Percolator.Domain.Identities.PublicIdentityId.New(), Percolator.Domain.Identities.ValueObjects.DeviceId.Primary);
        await _store.RegisterAsync(routingToken, DeliveryToken.FromSpan(RandomBytes(16)), DrainToken.GenerateRandom());

        var channel = Channel.CreateUnbounded<RelayQueuedEnvelopeRecord>();
        using var subscription = _store.SubscribeMailbox(routingToken, channel.Writer);

        var envelope = Envelope("q-live", 0x33);
        await _store.EnqueueEnvelopeAsync(routingToken, envelope);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var received = await channel.Reader.ReadAsync(timeout.Token);
        received.QueueId.Value.Should().Be("q-live");
    }

    [Test]
    public async Task GetDrainTokenAsync_ReturnsPersistedToken()
    {
        var routingToken = new RelayDeviceAccountId(Percolator.Domain.Identities.PublicIdentityId.New(), Percolator.Domain.Identities.ValueObjects.DeviceId.Primary);
        var drainToken = DrainToken.GenerateRandom();
        await _store.RegisterAsync(routingToken, DeliveryToken.FromSpan(RandomBytes(16)), drainToken);

        var restartedStore = new SqliteRelayMailboxCapabilityStore(_testDb.ContextFactory, _timeProvider,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<SqliteRelayMailboxCapabilityStore>.Instance);
        var stored = await restartedStore.GetDrainTokenAsync(routingToken);

        stored.Should().NotBeNull();
        stored!.Span.ToArray().Should().Equal(drainToken.Span.ToArray());
    }

    [Test]
    public async Task DrainAuthSeparation_UakCannotDrain_And_DrainTokenCannotDeliver()
    {
        var owner = PublicIdentityId.New();
        var d1 = new RelayDeviceAccountId(owner, DeviceId.Primary);
        var uak = DeliveryToken.FromSpan(RandomBytes(16));
        var drain = DrainToken.GenerateRandom();
        await _store.RegisterDeviceAsync(d1, new RegistrationId(33u), uak, drain);

        (await _store.VerifyDrainTokenAsync(d1, drain)).Should().BeTrue();
        (await _store.VerifyDrainTokenAsync(d1, DrainToken.FromSpan(uak.Span.ToArray().Concat(new byte[16]).ToArray()))).Should().BeFalse();
        (await _store.VerifyDeliveryTokenAsync(d1, DeliveryToken.FromSpan(drain.Span.Slice(0, 16)))).Should().BeFalse();
        (await _store.VerifyDeliveryTokenAsync(d1, uak)).Should().BeTrue();
    }

    [Test]
    public async Task EnqueueMultiDeviceAsync_AtomicMismatch_WritesZeroRows()
    {
        var owner = PublicIdentityId.New();
        var d1 = new RelayDeviceAccountId(owner, DeviceId.Primary);
        var d2 = new RelayDeviceAccountId(owner, new DeviceId(2));
        var uak = DeliveryToken.FromSpan(RandomBytes(16));
        await _store.RegisterDeviceAsync(d1, new RegistrationId(111u), uak, DrainToken.GenerateRandom());
        await _store.LinkDeviceAsync(owner, new DeviceId(2), new RegistrationId(222u), DrainToken.GenerateRandom());

        // Missing d2 + stale d1 registration id
        var env1 = new MailboxEnvelope(EnvelopeId.New(), d1, new byte[] { 1, 2, 3 }, _timeProvider.UtcNow, _timeProvider.UtcNow.AddDays(1));
        var result = await _store.EnqueueMultiDeviceAsync(
            owner,
            uak,
            authorizedByGroupToken: false,
            new Dictionary<DeviceId, (RegistrationId, MailboxEnvelope)> { [DeviceId.Primary] = (new RegistrationId(999u), env1) },
            envelopeType: 1u,
            maxMailboxBytes: 1024 * 1024,
            ephemeral: false);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value!.MissingDevices.Should().ContainSingle(d => d == new DeviceId(2));
        result.Value!.StaleDevices.Should().ContainSingle(d => d == DeviceId.Primary);
        (await _store.GetEnvelopesAsync(d1)).Should().BeEmpty();
        (await _store.GetEnvelopesAsync(d2)).Should().BeEmpty();
    }

    [Test]
    public async Task EnqueueMultiDeviceAsync_AuthorizedByGroupToken_SucceedsWithoutUakAndPreservesEnvelopeType()
    {
        var owner = PublicIdentityId.New();
        var d1 = new RelayDeviceAccountId(owner, DeviceId.Primary);
        var uak = DeliveryToken.FromSpan(RandomBytes(16));
        await _store.RegisterDeviceAsync(d1, new RegistrationId(42u), uak, DrainToken.GenerateRandom());

        var env = new MailboxEnvelope(EnvelopeId.New(), d1, new byte[] { 9, 8, 7 }, _timeProvider.UtcNow, _timeProvider.UtcNow.AddHours(1));
        var result = await _store.EnqueueMultiDeviceAsync(
            owner,
            presentedUak: null,
            authorizedByGroupToken: true,
            new Dictionary<DeviceId, (RegistrationId, MailboxEnvelope)> { [DeviceId.Primary] = (new RegistrationId(42u), env) },
            envelopeType: 2u,
            maxMailboxBytes: 1024 * 1024,
            ephemeral: false);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeNull();
        var drained = await _store.GetEnvelopesAsync(d1);
        drained.Should().ContainSingle();
        drained[0].EnvelopeType.Should().Be(2u);
    }

    [Test]
    public async Task EnqueueMultiRecipientAsync_AtomicMismatchAndUnregisteredUuids404()
    {
        var bob = PublicIdentityId.New();
        var charlie = PublicIdentityId.New();
        var deletedPeer = PublicIdentityId.New();
        var bobD1 = new RelayDeviceAccountId(bob, DeviceId.Primary);
        var charlieD1 = new RelayDeviceAccountId(charlie, DeviceId.Primary);
        await _store.RegisterDeviceAsync(bobD1, new RegistrationId(10u), DeliveryToken.FromSpan(RandomBytes(16)), DrainToken.GenerateRandom());
        await _store.RegisterDeviceAsync(charlieD1, new RegistrationId(20u), DeliveryToken.FromSpan(RandomBytes(16)), DrainToken.GenerateRandom());

        // 1) Phantom device on Charlie rolls back Bob too (0 writes).
        var badOutcome = await _store.EnqueueMultiRecipientAsync(
            new[]
            {
                new MultiRecipientMailboxItem(bob, new Dictionary<DeviceId, RegistrationId> { [DeviceId.Primary] = new RegistrationId(10u) }, new byte[] { 1 }, _timeProvider.UtcNow, _timeProvider.UtcNow.AddDays(1)),
                new MultiRecipientMailboxItem(charlie, new Dictionary<DeviceId, RegistrationId> { [DeviceId.Primary] = new RegistrationId(20u), [new DeviceId(9)] = new RegistrationId(99u) }, new byte[] { 2 }, _timeProvider.UtcNow, _timeProvider.UtcNow.AddDays(1))
            },
            maxMailboxBytes: 1024 * 1024,
            ephemeral: false);

        badOutcome.IsSuccess.Should().BeTrue();
        badOutcome.Value!.MismatchedRecipients.Should().ContainSingle(m => m.TargetIdentityId == charlie);
        badOutcome.Value!.MismatchedRecipients[0].ExtraDevices.Should().ContainSingle(d => d == new DeviceId(9));
        (await _store.GetEnvelopesAsync(bobD1)).Should().BeEmpty();
        (await _store.GetEnvelopesAsync(charlieD1)).Should().BeEmpty();

        // 2) Unregistered/deleted peer returns in UnregisteredRecipientIds (uuids404) while delivering to Bob.
        var okOutcome = await _store.EnqueueMultiRecipientAsync(
            new[]
            {
                new MultiRecipientMailboxItem(bob, new Dictionary<DeviceId, RegistrationId> { [DeviceId.Primary] = new RegistrationId(10u) }, new byte[] { 7 }, _timeProvider.UtcNow, _timeProvider.UtcNow.AddDays(1)),
                new MultiRecipientMailboxItem(deletedPeer, new Dictionary<DeviceId, RegistrationId> { [DeviceId.Primary] = new RegistrationId(1u) }, new byte[] { 8 }, _timeProvider.UtcNow, _timeProvider.UtcNow.AddDays(1))
            },
            maxMailboxBytes: 1024 * 1024,
            ephemeral: false);

        okOutcome.IsSuccess.Should().BeTrue();
        okOutcome.Value!.MismatchedRecipients.Should().BeEmpty();
        okOutcome.Value!.UnregisteredRecipientIds.Should().ContainSingle(id => id == deletedPeer);
        (await _store.GetEnvelopesAsync(bobD1)).Should().ContainSingle();
    }

    [Test]
    public async Task LinkDevice_PreservesAccountUak_And_RegisterDevice_PropagatesUakRotation()
    {
        var owner = PublicIdentityId.New();
        var d1 = new RelayDeviceAccountId(owner, DeviceId.Primary);
        var d2 = new RelayDeviceAccountId(owner, new DeviceId(2));
        var uak1 = DeliveryToken.FromSpan(RandomBytes(16));
        var uak2 = DeliveryToken.FromSpan(RandomBytes(16));
        var drain1 = DrainToken.GenerateRandom();

        (await _store.RegisterDeviceAsync(d1, new RegistrationId(100u), uak1, drain1)).IsSuccess.Should().BeTrue();
        (await _store.LinkDeviceAsync(owner, new DeviceId(2), new RegistrationId(200u), DrainToken.GenerateRandom())).IsSuccess.Should().BeTrue();
        (await _store.VerifyDeliveryTokenAsync(d2, uak1)).Should().BeTrue();

        // Rotate account UAK via primary device registration -> secondary device accepts uak2.
        (await _store.RegisterDeviceAsync(d1, new RegistrationId(100u), uak2, drain1)).IsSuccess.Should().BeTrue();
        (await _store.VerifyDeliveryTokenAsync(d2, uak2)).Should().BeTrue();

        var devices = await _store.ListDevicesAsync(owner);
        devices.Should().Equal((DeviceId.Primary, new RegistrationId(100u)), (new DeviceId(2), new RegistrationId(200u)));
    }

    [Test]
    public async Task EphemeralEnqueue_DropsWhenOffline_AndPushesWhenOnline()
    {
        var owner = PublicIdentityId.New();
        var d1 = new RelayDeviceAccountId(owner, DeviceId.Primary);
        var uak = DeliveryToken.FromSpan(RandomBytes(16));
        await _store.RegisterDeviceAsync(d1, new RegistrationId(55u), uak, DrainToken.GenerateRandom());

        var offlineEnv = new MailboxEnvelope(EnvelopeId.New(), d1, new byte[] { 1 }, _timeProvider.UtcNow, _timeProvider.UtcNow.AddMinutes(5));
        (await _store.EnqueueMultiDeviceAsync(
            owner, uak, false,
            new Dictionary<DeviceId, (RegistrationId, MailboxEnvelope)> { [DeviceId.Primary] = (new RegistrationId(55u), offlineEnv) },
            1u, 1024 * 1024, ephemeral: true)).IsSuccess.Should().BeTrue();
        (await _store.GetEnvelopesAsync(d1)).Should().BeEmpty();

        var channel = Channel.CreateUnbounded<RelayQueuedEnvelopeRecord>();
        using var sub = _store.SubscribeMailbox(d1, channel.Writer);
        var onlineEnv = new MailboxEnvelope(EnvelopeId.New(), d1, new byte[] { 2 }, _timeProvider.UtcNow, _timeProvider.UtcNow.AddMinutes(5));
        (await _store.EnqueueMultiDeviceAsync(
            owner, uak, false,
            new Dictionary<DeviceId, (RegistrationId, MailboxEnvelope)> { [DeviceId.Primary] = (new RegistrationId(55u), onlineEnv) },
            1u, 1024 * 1024, ephemeral: true)).IsSuccess.Should().BeTrue();

        channel.Reader.TryRead(out var live).Should().BeTrue();
        live!.EnvelopePayload.ToArray().Should().Equal(new byte[] { 2 });
        (await _store.GetEnvelopesAsync(d1)).Should().BeEmpty();
    }

    [Test]
    public async Task GetEnvelopesAsync_FiltersExpiredEnvelopes_And_DeleteAccountPurgesAll()
    {
        var owner = PublicIdentityId.New();
        var d1 = new RelayDeviceAccountId(owner, DeviceId.Primary);
        var uak = DeliveryToken.FromSpan(RandomBytes(16));
        await _store.RegisterDeviceAsync(d1, new RegistrationId(77u), uak, DrainToken.GenerateRandom());

        var shortTtl = new MailboxEnvelope(EnvelopeId.New(), d1, new byte[] { 5 }, _timeProvider.UtcNow, _timeProvider.UtcNow.AddMinutes(10));
        await _store.EnqueueMultiDeviceAsync(
            owner, uak, false,
            new Dictionary<DeviceId, (RegistrationId, MailboxEnvelope)> { [DeviceId.Primary] = (new RegistrationId(77u), shortTtl) },
            1u, 1024 * 1024, ephemeral: false);

        (await _store.GetEnvelopesAsync(d1)).Should().ContainSingle();

        _timeProvider.UtcNow = _timeProvider.UtcNow.AddMinutes(11);
        (await _store.GetEnvelopesAsync(d1)).Should().BeEmpty();

        await _store.DeleteAccountAsync(owner);
        (await _store.ListDevicesAsync(owner)).Should().BeEmpty();
    }
}
