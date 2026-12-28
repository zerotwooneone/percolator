namespace Percolator.Infrastructure.Tests.Security;

using System;
using System.Buffers.Binary;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Persistence.Entities;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Security;
using Percolator.Infrastructure.Tests.Persistence.TestSupport;
using Signal.Interop;

[TestFixture]
public sealed class RelayAciProofOfPossessionServiceTests
{
    private static (IdentityKey Public, byte[] Private) GenerateEd25519KeyPair()
    {
        var priv = new byte[32];
        var pub = new byte[32];
        SignalCrypto.GenerateEd25519KeyPair(priv, pub);
        return (IdentityKey.FromSpan(pub), priv);
    }

    private static byte[] BuildPayload(PublicIdentityId aci, ulong redemptionTimeEpochSeconds)
    {
        var prefix = "Percolator.IssueAuthCredential"u8;
        var payload = new byte[prefix.Length + 16 + 8];
        prefix.CopyTo(payload);
        aci.ToByteArray().CopyTo(payload.AsSpan(prefix.Length, 16));
        BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(prefix.Length + 16, 8), redemptionTimeEpochSeconds);
        return payload;
    }

    private static DeviceLinkProof Sign(byte[] privateKey, byte[] payload)
    {
        var sig = new byte[64];
        SignalCrypto.Ed25519Sign(privateKey, payload, sig);
        return DeviceLinkProof.FromBytesOwned(sig);
    }

    private static async Task HostIdentityKeyAsync(SqliteTestDb testDb, IdentityKey identityKey)
    {
        testDb.DbContext.RelayPreKeys.Add(new RelayPreKeyEntity
        {
            RoutingToken = Guid.NewGuid().ToByteArray(),
            DeviceId = 1,
            IdentityKey = identityKey.Span.ToArray(),
            SignedPreKey = new byte[] { 1 },
            SignedPreKeySignature = new byte[] { 2 },
            UpdatedAtUtc = DateTimeOffset.UtcNow
        });
        await testDb.DbContext.SaveChangesAsync();
    }

    private static (RelayAciProofOfPossessionService Service, SqliteRelayAciIdentityKeyPinRepository Pins) Build(SqliteTestDb testDb)
    {
        var pins = new SqliteRelayAciIdentityKeyPinRepository(testDb.ContextFactory);
        var preKeys = new SqliteRelayPreKeyRepository(testDb.ContextFactory);
        var service = new RelayAciProofOfPossessionService(pins, preKeys, TimeProvider.System);
        return (service, pins);
    }

    [Test]
    public async Task FirstSight_HostedKey_PinsAndSucceeds()
    {
        using var testDb = new SqliteTestDb();
        var (service, pins) = Build(testDb);
        var aci = PublicIdentityId.New();
        var (pub, priv) = GenerateEd25519KeyPair();
        const ulong redemption = 1_700_000_000UL;

        await HostIdentityKeyAsync(testDb, pub);

        var result = await service.VerifyProofOfPossessionAsync(aci, pub, Sign(priv, BuildPayload(aci, redemption)), redemption);

        result.IsSuccess.Should().BeTrue();
        var pinned = await pins.GetPinnedKeyAsync(aci);
        pinned.Should().NotBeNull();
        pinned!.Span.SequenceEqual(pub.Span).Should().BeTrue();
    }

    [Test]
    public async Task FirstSight_KeyNotHosted_RejectedWithUnknownAci()
    {
        using var testDb = new SqliteTestDb();
        var (service, pins) = Build(testDb);
        var aci = PublicIdentityId.New();
        var (pub, priv) = GenerateEd25519KeyPair();
        const ulong redemption = 1_700_000_000UL;

        var result = await service.VerifyProofOfPossessionAsync(aci, pub, Sign(priv, BuildPayload(aci, redemption)), redemption);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("UNKNOWN_ACI");
        (await pins.GetPinnedKeyAsync(aci)).Should().BeNull();
    }

    [Test]
    public async Task InvalidSignature_RejectedBeforePinLookup()
    {
        using var testDb = new SqliteTestDb();
        var (service, pins) = Build(testDb);
        var aci = PublicIdentityId.New();
        var (pub, priv) = GenerateEd25519KeyPair();
        const ulong redemption = 1_700_000_000UL;

        await HostIdentityKeyAsync(testDb, pub);

        // Signature over a different redemption time does not verify.
        var badProof = Sign(priv, BuildPayload(aci, redemption + 1));
        var result = await service.VerifyProofOfPossessionAsync(aci, pub, badProof, redemption);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("POP_SIGNATURE_INVALID");
        (await pins.GetPinnedKeyAsync(aci)).Should().BeNull();
    }

    [Test]
    public async Task SubsequentSight_DifferentKey_RejectedWithMismatch()
    {
        using var testDb = new SqliteTestDb();
        var (service, _) = Build(testDb);
        var aci = PublicIdentityId.New();
        var (pub1, priv1) = GenerateEd25519KeyPair();
        var (pub2, priv2) = GenerateEd25519KeyPair();
        const ulong redemption = 1_700_000_000UL;

        await HostIdentityKeyAsync(testDb, pub1);
        await HostIdentityKeyAsync(testDb, pub2);

        var first = await service.VerifyProofOfPossessionAsync(aci, pub1, Sign(priv1, BuildPayload(aci, redemption)), redemption);
        first.IsSuccess.Should().BeTrue();

        var second = await service.VerifyProofOfPossessionAsync(aci, pub2, Sign(priv2, BuildPayload(aci, redemption)), redemption);
        second.IsSuccess.Should().BeFalse();
        second.Error!.Code.Should().Be("ACI_KEY_MISMATCH");
    }

    [Test]
    public async Task SubsequentSight_SameKey_SucceedsWithoutHostedCheck()
    {
        using var testDb = new SqliteTestDb();
        var (service, _) = Build(testDb);
        var aci = PublicIdentityId.New();
        var (pub, priv) = GenerateEd25519KeyPair();
        const ulong redemption = 1_700_000_000UL;

        await HostIdentityKeyAsync(testDb, pub);
        var first = await service.VerifyProofOfPossessionAsync(aci, pub, Sign(priv, BuildPayload(aci, redemption)), redemption);
        first.IsSuccess.Should().BeTrue();

        // Remove the hosted bundle: the pin alone must authorize subsequent issuance.
        testDb.DbContext.RelayPreKeys.RemoveRange(testDb.DbContext.RelayPreKeys);
        await testDb.DbContext.SaveChangesAsync();

        var second = await service.VerifyProofOfPossessionAsync(aci, pub, Sign(priv, BuildPayload(aci, redemption + 60)), redemption + 60);
        second.IsSuccess.Should().BeTrue();
    }

    [Test]
    public async Task TryPinAsync_SecondInsert_LosesRace()
    {
        using var testDb = new SqliteTestDb();
        var pins = new SqliteRelayAciIdentityKeyPinRepository(testDb.ContextFactory);
        var aci = PublicIdentityId.New();
        var (pub1, _) = GenerateEd25519KeyPair();
        var (pub2, _) = GenerateEd25519KeyPair();
        var now = DateTimeOffset.UtcNow;

        (await pins.TryPinAsync(aci, pub1, now)).Should().BeTrue();
        (await pins.TryPinAsync(aci, pub2, now)).Should().BeFalse();

        var pinned = await pins.GetPinnedKeyAsync(aci);
        pinned.Should().NotBeNull();
        pinned!.Span.SequenceEqual(pub1.Span).Should().BeTrue();
    }
}
