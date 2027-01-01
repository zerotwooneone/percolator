namespace Percolator.Domain.Delivery.Hosting;

using System;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

public enum RegistrationModerationStatus
{
    PendingApproval = 0,
    Approved = 1,
    Rejected = 2,
    Blocked = 3
}

/// <summary>
/// Account-level moderation record for a first-time mailbox registration request.
/// Keyed by the applicant account ACI (Signal-exact first-time registration is account-level).
/// </summary>
/// <param name="ApplicantIdentityKey">The 32-byte account IK the applicant proved at request
/// time — approval binds the ACI to this key, so a different key cannot squat the approved ACI.</param>
public sealed record PendingMailboxRegistration(
    PublicIdentityId RelayIdentityId,
    PublicIdentityId ApplicantIdentityId,
    IdentityKey ApplicantIdentityKey,
    RegistrationModerationStatus Status,
    DateTimeOffset RequestedAtUtc,
    DateTimeOffset? DecidedAtUtc = null);
