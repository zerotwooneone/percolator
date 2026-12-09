using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Delivery.ValueObjects;

/// <summary>
/// libsignal-exact content hint carried by a <see cref="DecryptionErrorReceipt"/>, telling the
/// original sender which self-healing action applies.
/// </summary>
public static class DecryptionErrorContentHint
{
    /// <summary>Unknown / unspecified content.</summary>
    public const byte Default = 0;

    /// <summary>1:1 resendable content — triggers re-handshake.</summary>
    public const byte Resendable = 1;

    /// <summary>Group SenderKey content — triggers SKDM re-distribution.</summary>
    public const byte Implicit = 2;
}

/// <summary>
/// Plaintext self-healing receipt sent back to the original sender when sealed decryption fails,
/// carrying only non-sensitive metadata (never plaintext). Rate-limited per
/// (peer, channel) by the application layer and ignored for blocked/unknown contacts.
/// </summary>
public sealed record DecryptionErrorReceipt(
    PublicIdentityId OriginalSenderId,
    DeviceId OriginalSenderDeviceId,
    ulong OriginalTimestampUnixMs,
    byte ContentHint);
