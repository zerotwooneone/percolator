namespace Percolator.Domain.Delivery.Hosting;

using System;
using Percolator.Domain.Identities;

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
public sealed record PendingMailboxRegistration(
    PublicIdentityId RelayIdentityId,
    PublicIdentityId ApplicantIdentityId,
    RegistrationModerationStatus Status,
    DateTimeOffset RequestedAtUtc,
    DateTimeOffset? DecidedAtUtc = null);
