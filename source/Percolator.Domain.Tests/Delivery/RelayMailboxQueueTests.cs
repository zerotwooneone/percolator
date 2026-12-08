using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Tests.TestDoubles;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Tests.Delivery;

[TestFixture]
public class RelayMailboxQueueTests
{
    private FakeDateTimeProvider _timeProvider = null!;
    private PublicIdentityId _relayIdentityId;
    private RelayMailboxQueue _queue = null!;
    private PublicIdentityId _ownerIdentityId;
    private RelayDeviceAccountId _recipient;
    private DeliveryToken _deliveryToken = null!;
    private DrainToken _drainToken = null!;
    private RegistrationId _registrationId;

    [SetUp]
    public void SetUp()
    {
        _timeProvider = new FakeDateTimeProvider(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero));
        _relayIdentityId = PublicIdentityId.New();
        _queue = new RelayMailboxQueue(_relayIdentityId);
        _ownerIdentityId = PublicIdentityId.New();
        _recipient = new RelayDeviceAccountId(_ownerIdentityId, DeviceId.Primary);
        _deliveryToken = DeliveryToken.FromSpan(new byte[16]);
        _drainToken = DrainToken.GenerateRandom();
        _registrationId = RegistrationId.GenerateRandom();

        _queue.RegisterRecipient(_recipient, _deliveryToken, _drainToken, _registrationId);
    }

    [TearDown]
    public void TearDown()
    {
        _deliveryToken?.Dispose();
        _drainToken?.Dispose();
    }

    private MailboxEnvelope MakeEnvelope(RelayDeviceAccountId recipient, byte fill = 1, int size = 3, int ttlDays = 7)
    {
        return new MailboxEnvelope(
            EnvelopeId.New(),
            recipient,
            Enumerable.Repeat(fill, size).ToArray(),
            _timeProvider.UtcNow,
            _timeProvider.UtcNow.AddDays(ttlDays));
    }

    [Test]
    public void Enqueue_WithValidDeliveryToken_StoresEnvelope()
    {
        var envelope = MakeEnvelope(_recipient);

        var result = _queue.Enqueue(envelope, _deliveryToken, _timeProvider);

        result.IsSuccess.Should().BeTrue();
        _queue.TotalCount.Should().Be(1);
    }

    [Test]
    public void Enqueue_WithDuplicateEnvelopeId_ReturnsDuplicateEnvelopeIdError()
    {
        var duplicateId = EnvelopeId.New();
        var env1 = new MailboxEnvelope(duplicateId, _recipient, new byte[] { 1 }, _timeProvider.UtcNow, _timeProvider.UtcNow.AddDays(7));
        var env2 = new MailboxEnvelope(duplicateId, _recipient, new byte[] { 2 }, _timeProvider.UtcNow, _timeProvider.UtcNow.AddDays(7));

        _queue.Enqueue(env1, _deliveryToken, _timeProvider).IsSuccess.Should().BeTrue();
        var duplicateResult = _queue.Enqueue(env2, _deliveryToken, _timeProvider);

        duplicateResult.IsFailure.Should().BeTrue();
        duplicateResult.Error.Code.Should().Be("DUPLICATE_ENVELOPE_ID");
        _queue.TotalCount.Should().Be(1);
    }

    [Test]
    public void Enqueue_WhenEnvelopeAlreadyExpired_ReturnsEnvelopeExpiredError()
    {
        var expiredEnvelope = new MailboxEnvelope(
            EnvelopeId.New(),
            _recipient,
            new byte[] { 1, 2, 3 },
            _timeProvider.UtcNow.AddDays(-2),
            _timeProvider.UtcNow.AddDays(-1));

        var result = _queue.Enqueue(expiredEnvelope, _deliveryToken, _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ENVELOPE_EXPIRED");
        _queue.TotalCount.Should().Be(0);
    }

    [Test]
    public void Enqueue_WithUnauthorizedDeliveryToken_ReturnsError()
    {
        using var invalidToken = DeliveryToken.FromSpan(Enumerable.Repeat((byte)0xFF, 16).ToArray());
        var envelope = MakeEnvelope(_recipient);

        var result = _queue.Enqueue(envelope, invalidToken, _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("UNAUTHORIZED_DELIVERY_TOKEN");
        _queue.TotalCount.Should().Be(0);
    }

    [Test]
    public void Enqueue_WhenEnvelopeExceedsMaxSize_ReturnsEnvelopeTooLargeError()
    {
        var smallSizePolicy = new PurgePolicy(
            DefaultTtl: TimeSpan.FromDays(1),
            MaxRetainedEnvelopes: 100,
            MaxEnvelopeSizeBytes: 50);

        var envelope = new MailboxEnvelope(
            EnvelopeId.New(),
            _recipient,
            new byte[51],
            _timeProvider.UtcNow,
            _timeProvider.UtcNow.AddDays(1));

        var result = _queue.Enqueue(envelope, _deliveryToken, _timeProvider, smallSizePolicy);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ENVELOPE_TOO_LARGE");
        _queue.TotalCount.Should().Be(0);
    }

    [Test]
    public void Enqueue_WhenQuotaExceeded_ReturnsQuotaExceededError()
    {
        var tightPolicy = new PurgePolicy(DefaultTtl: TimeSpan.FromDays(1), MaxRetainedEnvelopes: 1);

        var env1 = MakeEnvelope(_recipient, fill: 1, size: 1, ttlDays: 1);
        var env2 = MakeEnvelope(_recipient, fill: 2, size: 1, ttlDays: 1);

        _queue.Enqueue(env1, _deliveryToken, _timeProvider, tightPolicy).IsSuccess.Should().BeTrue();
        var result = _queue.Enqueue(env2, _deliveryToken, _timeProvider, tightPolicy);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("MAILBOX_QUOTA_EXCEEDED");
        _queue.TotalCount.Should().Be(1);
    }

    [Test]
    public void PurgeExpired_RemovesOnlyExpiredEnvelopes()
    {
        var shortLivedEnv = MakeEnvelope(_recipient, fill: 1, size: 1, ttlDays: 1);
        var longLivedEnv = MakeEnvelope(_recipient, fill: 2, size: 1, ttlDays: 5);

        _queue.Enqueue(shortLivedEnv, _deliveryToken, _timeProvider).IsSuccess.Should().BeTrue();
        _queue.Enqueue(longLivedEnv, _deliveryToken, _timeProvider).IsSuccess.Should().BeTrue();

        _timeProvider.Advance(TimeSpan.FromDays(2));

        int removed = _queue.PurgeExpired(_timeProvider);

        removed.Should().Be(1);
        _queue.TotalCount.Should().Be(1);
        _queue.Envelopes.Single().Id.Should().Be(longLivedEnv.Id);
    }

    [Test]
    public void TryDrainForToken_WithValidDrainToken_RemovesAndReturnsMatchingEnvelopes()
    {
        var otherOwner = PublicIdentityId.New();
        var otherAccount = new RelayDeviceAccountId(otherOwner, DeviceId.Primary);
        using var otherDeliveryToken = DeliveryToken.FromSpan(new byte[16]);
        using var otherDrainToken = DrainToken.GenerateRandom();
        _queue.RegisterRecipient(otherAccount, otherDeliveryToken, otherDrainToken, RegistrationId.GenerateRandom());

        var env1 = MakeEnvelope(_recipient, fill: 1, size: 1, ttlDays: 1);
        var env2 = MakeEnvelope(otherAccount, fill: 2, size: 1, ttlDays: 1);
        var env3 = MakeEnvelope(_recipient, fill: 3, size: 1, ttlDays: 1);

        _queue.Enqueue(env1, _deliveryToken, _timeProvider);
        _queue.Enqueue(env2, otherDeliveryToken, _timeProvider);
        _queue.Enqueue(env3, _deliveryToken, _timeProvider);

        var drained = _queue.TryDrainForToken(_recipient, _drainToken);

        drained.IsSuccess.Should().BeTrue();
        drained.Value.Should().HaveCount(2);
        drained.Value.Select(e => e.Id).Should().Contain([env1.Id, env3.Id]);
        _queue.TotalCount.Should().Be(1);
        _queue.Envelopes.Single().Id.Should().Be(env2.Id);
    }

    [Test]
    public void TryDrainForToken_WhenNonExistentAccount_ReturnsUnauthorized()
    {
        var unknownAccount = new RelayDeviceAccountId(PublicIdentityId.New(), DeviceId.Primary);
        using var drainToken = DrainToken.GenerateRandom();

        var result = _queue.TryDrainForToken(unknownAccount, drainToken);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("UNAUTHORIZED_DRAIN_TOKEN");
    }

    [Test]
    public void DrainAuthSeparation_UakCannotDrain_PerDeviceDrainTokenSucceeds()
    {
        var env = MakeEnvelope(_recipient, fill: 42, size: 1, ttlDays: 1);
        _queue.Enqueue(env, _deliveryToken, _timeProvider).IsSuccess.Should().BeTrue();

        // The 16-byte account-wide UAK is a DeliveryToken, not a DrainToken — it is not even
        // type-compatible with the drain API. A wrong random drain token must be rejected.
        using var wrongDrainToken = DrainToken.GenerateRandom();
        var unauthorizedDrain = _queue.TryDrainForToken(_recipient, wrongDrainToken);
        unauthorizedDrain.IsFailure.Should().BeTrue();
        unauthorizedDrain.Error.Code.Should().Be("UNAUTHORIZED_DRAIN_TOKEN");
        _queue.TotalCount.Should().Be(1);

        // Recipient draining with the correct per-device drain token succeeds.
        var authorizedDrain = _queue.TryDrainForToken(_recipient, _drainToken);
        authorizedDrain.IsSuccess.Should().BeTrue();
        authorizedDrain.Value.Should().ContainSingle(e => e.Id == env.Id);
        _queue.TotalCount.Should().Be(0);
    }

    [Test]
    public void EnqueueMultiDevice_AllDevicesMatch_StoresAllEnvelopes()
    {
        var device2 = new RelayDeviceAccountId(_ownerIdentityId, new DeviceId(2));
        using var drain2 = DrainToken.GenerateRandom();
        var reg2 = RegistrationId.GenerateRandom();
        _queue.RegisterRecipient(device2, _deliveryToken, drain2, reg2);

        var env1 = MakeEnvelope(_recipient, fill: 1, size: 1, ttlDays: 1);
        var env2 = MakeEnvelope(device2, fill: 2, size: 1, ttlDays: 1);

        var deviceEnvelopes = new Dictionary<DeviceId, (RegistrationId, MailboxEnvelope)>
        {
            [_recipient.DeviceId] = (_registrationId, env1),
            [device2.DeviceId] = (reg2, env2)
        };

        var result = _queue.EnqueueMultiDevice(_ownerIdentityId, deviceEnvelopes, _deliveryToken, _timeProvider);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeNull();
        _queue.TotalCount.Should().Be(2);
    }

    [Test]
    public void EnqueueMultiDevice_MissingDevice_ReturnsMismatchedDeviceSetWithZeroPartialWrites()
    {
        var device2 = new RelayDeviceAccountId(_ownerIdentityId, new DeviceId(2));
        using var drain2 = DrainToken.GenerateRandom();
        var reg2 = RegistrationId.GenerateRandom();
        _queue.RegisterRecipient(device2, _deliveryToken, drain2, reg2);

        // Sender only targets device 1, omitting registered device 2.
        var env1 = MakeEnvelope(_recipient, fill: 1, size: 1, ttlDays: 1);
        var deviceEnvelopes = new Dictionary<DeviceId, (RegistrationId, MailboxEnvelope)>
        {
            [_recipient.DeviceId] = (_registrationId, env1)
        };

        var result = _queue.EnqueueMultiDevice(_ownerIdentityId, deviceEnvelopes, _deliveryToken, _timeProvider);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value!.MissingDevices.Should().ContainSingle(d => d.Value == 2);
        result.Value.ExtraDevices.Should().BeEmpty();
        result.Value.StaleDevices.Should().BeEmpty();
        _queue.TotalCount.Should().Be(0);
    }

    [Test]
    public void EnqueueMultiDevice_ExtraDevice_ReturnsMismatchedDeviceSet()
    {
        var env1 = MakeEnvelope(_recipient, fill: 1, size: 1, ttlDays: 1);
        var ghostDevice = new DeviceId(7);
        var ghostAccount = new RelayDeviceAccountId(_ownerIdentityId, ghostDevice);
        var envGhost = MakeEnvelope(ghostAccount, fill: 2, size: 1, ttlDays: 1);

        var deviceEnvelopes = new Dictionary<DeviceId, (RegistrationId, MailboxEnvelope)>
        {
            [_recipient.DeviceId] = (_registrationId, env1),
            [ghostDevice] = (RegistrationId.GenerateRandom(), envGhost)
        };

        var result = _queue.EnqueueMultiDevice(_ownerIdentityId, deviceEnvelopes, _deliveryToken, _timeProvider);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value!.ExtraDevices.Should().ContainSingle(d => d.Value == 7);
        _queue.TotalCount.Should().Be(0);
    }

    [Test]
    public void EnqueueMultiDevice_StaleRegistrationId_ReturnsMismatchedDeviceSet()
    {
        var env1 = MakeEnvelope(_recipient, fill: 1, size: 1, ttlDays: 1);
        var staleRegistration = RegistrationId.GenerateRandom();
        while (staleRegistration == _registrationId)
        {
            staleRegistration = RegistrationId.GenerateRandom();
        }

        var deviceEnvelopes = new Dictionary<DeviceId, (RegistrationId, MailboxEnvelope)>
        {
            [_recipient.DeviceId] = (staleRegistration, env1)
        };

        var result = _queue.EnqueueMultiDevice(_ownerIdentityId, deviceEnvelopes, _deliveryToken, _timeProvider);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value!.StaleDevices.Should().ContainSingle(d => d == DeviceId.Primary);
        _queue.TotalCount.Should().Be(0);
    }

    [Test]
    public void EnqueueMultiDevice_WhenOneEnvelopeInvalid_WritesNothing()
    {
        var device2 = new RelayDeviceAccountId(_ownerIdentityId, new DeviceId(2));
        using var drain2 = DrainToken.GenerateRandom();
        var reg2 = RegistrationId.GenerateRandom();
        _queue.RegisterRecipient(device2, _deliveryToken, drain2, reg2);

        var validEnv = MakeEnvelope(_recipient, fill: 1, size: 1, ttlDays: 1);
        var expiredEnv = new MailboxEnvelope(
            EnvelopeId.New(),
            device2,
            new byte[] { 2 },
            _timeProvider.UtcNow.AddDays(-2),
            _timeProvider.UtcNow.AddDays(-1));

        var deviceEnvelopes = new Dictionary<DeviceId, (RegistrationId, MailboxEnvelope)>
        {
            [_recipient.DeviceId] = (_registrationId, validEnv),
            [device2.DeviceId] = (reg2, expiredEnv)
        };

        var result = _queue.EnqueueMultiDevice(_ownerIdentityId, deviceEnvelopes, _deliveryToken, _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ENVELOPE_EXPIRED");
        _queue.TotalCount.Should().Be(0, "an invalid batch must produce zero partial writes");
    }

    [Test]
    public void EnqueueMultiDevice_WhenEnvelopeRecipientMismatchesKey_WritesNothing()
    {
        var device2 = new RelayDeviceAccountId(_ownerIdentityId, new DeviceId(2));
        using var drain2 = DrainToken.GenerateRandom();
        var reg2 = RegistrationId.GenerateRandom();
        _queue.RegisterRecipient(device2, _deliveryToken, drain2, reg2);

        var env1 = MakeEnvelope(_recipient, fill: 1, size: 1, ttlDays: 1);
        // Envelope for device 2 but addressed to device 1's recipient.
        var wrongRecipientEnv = MakeEnvelope(_recipient, fill: 2, size: 1, ttlDays: 1);

        var deviceEnvelopes = new Dictionary<DeviceId, (RegistrationId, MailboxEnvelope)>
        {
            [_recipient.DeviceId] = (_registrationId, env1),
            [device2.DeviceId] = (reg2, wrongRecipientEnv)
        };

        var result = _queue.EnqueueMultiDevice(_ownerIdentityId, deviceEnvelopes, _deliveryToken, _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ENVELOPE_RECIPIENT_MISMATCH");
        _queue.TotalCount.Should().Be(0);
    }

    [Test]
    public void EnqueueMultiDevice_WhenBatchExceedsQuota_WritesNothing()
    {
        var device2 = new RelayDeviceAccountId(_ownerIdentityId, new DeviceId(2));
        using var drain2 = DrainToken.GenerateRandom();
        var reg2 = RegistrationId.GenerateRandom();
        _queue.RegisterRecipient(device2, _deliveryToken, drain2, reg2);

        var tightPolicy = new PurgePolicy(DefaultTtl: TimeSpan.FromDays(1), MaxRetainedEnvelopes: 1);

        var env1 = MakeEnvelope(_recipient, fill: 1, size: 1, ttlDays: 1);
        var env2 = MakeEnvelope(device2, fill: 2, size: 1, ttlDays: 1);

        var deviceEnvelopes = new Dictionary<DeviceId, (RegistrationId, MailboxEnvelope)>
        {
            [_recipient.DeviceId] = (_registrationId, env1),
            [device2.DeviceId] = (reg2, env2)
        };

        var result = _queue.EnqueueMultiDevice(_ownerIdentityId, deviceEnvelopes, _deliveryToken, _timeProvider, tightPolicy);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("MAILBOX_QUOTA_EXCEEDED");
        _queue.TotalCount.Should().Be(0);
    }

    [Test]
    public void EnqueueMultiDevice_UnauthorizedUak_ReturnsFailure()
    {
        using var invalidToken = DeliveryToken.FromSpan(Enumerable.Repeat((byte)0xFF, 16).ToArray());
        var env1 = MakeEnvelope(_recipient, fill: 1, size: 1, ttlDays: 1);
        var deviceEnvelopes = new Dictionary<DeviceId, (RegistrationId, MailboxEnvelope)>
        {
            [_recipient.DeviceId] = (_registrationId, env1)
        };

        var result = _queue.EnqueueMultiDevice(_ownerIdentityId, deviceEnvelopes, invalidToken, _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("UNAUTHORIZED_DELIVERY_TOKEN");
        _queue.TotalCount.Should().Be(0);
    }

    [Test]
    public void MultiDeviceIsolation_DevicesShareUakForEnqueueButDrainIndependently()
    {
        var device2 = new RelayDeviceAccountId(_ownerIdentityId, new DeviceId(2));
        using var drain2 = DrainToken.GenerateRandom();
        var reg2 = RegistrationId.GenerateRandom();
        _queue.RegisterRecipient(device2, _deliveryToken, drain2, reg2);

        var env1 = MakeEnvelope(_recipient, fill: 1, size: 1, ttlDays: 1);
        var env2 = MakeEnvelope(device2, fill: 2, size: 1, ttlDays: 1);

        // Same account-wide UAK authorizes enqueue to both devices.
        _queue.Enqueue(env1, _deliveryToken, _timeProvider).IsSuccess.Should().BeTrue();
        _queue.Enqueue(env2, _deliveryToken, _timeProvider).IsSuccess.Should().BeTrue();

        // Draining device 1 yields only device-1 envelopes; device 2's mail is untouched.
        var drain1 = _queue.TryDrainForToken(_recipient, _drainToken);
        drain1.IsSuccess.Should().BeTrue();
        drain1.Value.Should().ContainSingle(e => e.Id == env1.Id);
        _queue.TotalCount.Should().Be(1);
        _queue.Envelopes.Single().Id.Should().Be(env2.Id);

        // Device 1's drain token cannot drain device 2.
        var crossDrain = _queue.TryDrainForToken(device2, _drainToken);
        crossDrain.IsFailure.Should().BeTrue();

        // Device 2 drains with its own token.
        var drain2Result = _queue.TryDrainForToken(device2, drain2);
        drain2Result.IsSuccess.Should().BeTrue();
        drain2Result.Value.Should().ContainSingle(e => e.Id == env2.Id);
        _queue.TotalCount.Should().Be(0);
    }

    [Test]
    public void RegisterRecipient_SecondDeviceRegistration_OverwritesAccountWideUak()
    {
        var device2 = new RelayDeviceAccountId(_ownerIdentityId, new DeviceId(2));
        using var drain2 = DrainToken.GenerateRandom();
        using var rotatedUak = DeliveryToken.FromSpan(Enumerable.Repeat((byte)0xAB, 16).ToArray());
        _queue.RegisterRecipient(device2, rotatedUak, drain2, RegistrationId.GenerateRandom());

        // Old UAK no longer authorizes enqueue — rotation propagated across the account.
        var env = MakeEnvelope(_recipient);
        var staleResult = _queue.Enqueue(env, _deliveryToken, _timeProvider);
        staleResult.IsFailure.Should().BeTrue();
        staleResult.Error.Code.Should().Be("UNAUTHORIZED_DELIVERY_TOKEN");

        // New UAK authorizes enqueue to either device.
        var rotatedResult = _queue.Enqueue(env, rotatedUak, _timeProvider);
        rotatedResult.IsSuccess.Should().BeTrue();
    }
}
