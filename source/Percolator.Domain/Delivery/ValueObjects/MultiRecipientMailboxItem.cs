namespace Percolator.Domain.Delivery.ValueObjects;

using System;
using System.Collections.Generic;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

/// <summary>
/// One sliced recipient entry extracted from an unsliced multi-recipient sealed-sender
/// (<c>0x23</c> MRM) payload, carrying the sender's expected <c>(DeviceId -> RegistrationId)</c>
/// map for atomic relay validation.
/// </summary>
public sealed record MultiRecipientMailboxItem(
    PublicIdentityId RecipientId,
    IReadOnlyDictionary<DeviceId, RegistrationId> ExpectedDevices,
    ReadOnlyMemory<byte> ReceivedMessageBytes,
    DateTimeOffset EnqueuedAtUtc,
    DateTimeOffset ExpiresAtUtc);

/// <summary>
/// Outcome of an atomic multi-recipient enqueue: any resolved accounts with device or
/// registration-id mismatches (which roll back the entire batch with zero writes) plus any
/// recipient ACIs that have no registered devices on this relay (Signal <c>uuids404</c>).
/// </summary>
public sealed record MultiRecipientEnqueueOutcome(
    IReadOnlyList<MismatchedDeviceSet> MismatchedRecipients,
    IReadOnlyList<PublicIdentityId> UnregisteredRecipientIds);
