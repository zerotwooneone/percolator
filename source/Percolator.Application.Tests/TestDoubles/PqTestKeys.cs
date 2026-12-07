using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;

namespace Percolator.Application.Tests.TestDoubles;

/// <summary>
/// Valid-length dummy PQ key material for tests that construct <see cref="PreKeyBundle"/>s
/// or handshake envelopes without exercising PQ cryptography. Distinct fill bytes per
/// artifact keep accidental cross-use visible in assertions.
/// </summary>
public static class PqTestKeys
{
    public static PqPreKeyPublicBytes DummyPublicKey(byte fill = 0x50)
    {
        var bytes = new byte[1569];
        bytes.AsSpan().Fill(fill);
        return PqPreKeyPublicBytes.FromBytesOwned(bytes);
    }

    public static PqKemCiphertextBytes DummyCiphertext(byte fill = 0x51)
    {
        var bytes = new byte[1569];
        bytes.AsSpan().Fill(fill);
        return PqKemCiphertextBytes.FromBytesOwned(bytes);
    }

    public static DeviceLinkProof DummySignature(byte fill = 0x52)
    {
        var bytes = new byte[64];
        bytes.AsSpan().Fill(fill);
        return DeviceLinkProof.FromBytesOwned(bytes);
    }
}
