namespace Percolator.Domain.Delivery.ValueObjects;

public readonly record struct MailboxEnvelope(
    EnvelopeId Id,
    RelayDeviceAccountId Recipient,
    ReadOnlyMemory<byte> Ciphertext,
    DateTimeOffset EnqueuedAtUtc,
    DateTimeOffset ExpiresAtUtc);
