namespace Percolator.Domain.Common;

/// <summary>
/// String codes carried on <see cref="DomainError.Code"/> that form a cross-layer
/// contract: they are raised in one layer (domain aggregate, ingress pipeline,
/// relay ledger, gRPC adapter) and consumed by name in another (retriable-ingress
/// classification, reconcile gating, RPC status mapping). Raise and consume sites
/// must reference these constants so a rename breaks compilation instead of
/// silently disabling a recovery path. Codes not consumed by name stay literal at
/// their raise site — do not add them here.
/// </summary>
public static class DomainErrorCodes
{
    /// <summary>Raised by <c>GroupChannel</c> when the payload author is not an active member; retriable — roster lag.</summary>
    public const string SenderNotMember = "SENDER_NOT_MEMBER";

    /// <summary>Raised when sender/recipient is not an active member of the group channel; retriable or reconcile-terminal by context.</summary>
    public const string UnauthorizedGroup = "UNAUTHORIZED_GROUP";

    /// <summary>Raised by the group cipher when no sender-key record exists; retriable — key distribution lag.</summary>
    public const string SenderKeyMissing = "SENDER_KEY_MISSING";

    /// <summary>Raised by the relay group ledger for an invalid ZK presentation; also mapped from gRPC PermissionDenied.</summary>
    public const string InvalidZkProof = "INVALID_ZK_PROOF";

    /// <summary>Raised by the relay group ledger when the group creator is still pending.</summary>
    public const string CreatorCannotBePending = "CREATOR_CANNOT_BE_PENDING";

    /// <summary>Raised by the relay group ledger for a mutation the signer may not apply.</summary>
    public const string UnauthorizedMutation = "UNAUTHORIZED_MUTATION";

    /// <summary>Raised when the addressed channel does not exist; reconcile-terminal.</summary>
    public const string ChannelNotFound = "CHANNEL_NOT_FOUND";

    /// <summary>Raised when group credentials or the relay endpoint are missing; reconcile-terminal.</summary>
    public const string CredentialsNotFound = "CREDENTIALS_NOT_FOUND";

    /// <summary>Raised by the relay group ledger (and ledger persistence CAS) when a commit targets a stale epoch; retriable — client re-reads head and retries.</summary>
    public const string EpochConflict = "EPOCH_CONFLICT";

    /// <summary>Raised when the recipient contact/channel was deleted or blocked mid-flight; terminal — the outbox row is already gone and must not be re-persisted.</summary>
    public const string ContactTeardown = "CONTACT_TEARDOWN";
}
