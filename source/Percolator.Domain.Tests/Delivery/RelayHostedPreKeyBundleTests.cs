using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;

namespace Percolator.Domain.Tests.Delivery;

[TestFixture]
public sealed class RelayHostedPreKeyBundleTests
{
    [Test]
    public void UpdateRegistrationId_ValidId_UpdatesBundleAndConsumedPreKeyBundle()
    {
        var account = new RelayDeviceAccountId(PublicIdentityId.New(), DeviceId.Primary);
        var bundle = RelayHostedPreKeyBundle.Rehydrate(
            account,
            new RegistrationId(42u),
            IdentityKey.FromSpan(new byte[32]),
            DhPublicKey.FromSpan(new byte[32]),
            DeviceLinkProof.FromSpan(new byte[64]),
            SignedPreKeyId.First,
            new HostedPqOneTimePreKey(
                new PqPreKeyId(1u),
                PqPreKeyPublicBytes.FromSpan(new byte[1569]),
                DeviceLinkProof.FromSpan(new byte[64])));

        var update = bundle.UpdateRegistrationId(new RegistrationId(9001u));

        Assert.That(update.IsSuccess, Is.True);
        Assert.That(bundle.RegistrationId, Is.EqualTo(new RegistrationId(9001u)));

        var consumed = bundle.ConsumeBundle();
        Assert.That(consumed.IsSuccess, Is.True);
        Assert.That(consumed.Value!.RegistrationId, Is.EqualTo(new RegistrationId(9001u)));
    }

    [Test]
    public void UpdateRegistrationId_InvalidId_FailsAndPreservesExisting()
    {
        var account = new RelayDeviceAccountId(PublicIdentityId.New(), DeviceId.Primary);
        var bundle = RelayHostedPreKeyBundle.Rehydrate(
            account,
            new RegistrationId(42u),
            IdentityKey.FromSpan(new byte[32]),
            DhPublicKey.FromSpan(new byte[32]),
            DeviceLinkProof.FromSpan(new byte[64]),
            SignedPreKeyId.First,
            new HostedPqOneTimePreKey(
                new PqPreKeyId(1u),
                PqPreKeyPublicBytes.FromSpan(new byte[1569]),
                DeviceLinkProof.FromSpan(new byte[64])));

        var update = bundle.UpdateRegistrationId(default);

        Assert.That(update.IsFailure, Is.True);
        Assert.That(update.Error!.Code, Is.EqualTo("INVALID_REGISTRATION_ID"));
        Assert.That(bundle.RegistrationId, Is.EqualTo(new RegistrationId(42u)));
    }
}
