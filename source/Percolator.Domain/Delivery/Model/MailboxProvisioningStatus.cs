namespace Percolator.Domain.Delivery.Model;

/// <summary>
/// Server-side outcome of a mailbox registration RPC.
/// <see cref="PendingApproval"/> is a valid, recoverable domain state — the relay
/// queued the registration for operator moderation and bound no credentials.
/// The same <see cref="MailboxTokenTriad"/> must be re-presented on retry; the
/// tokens must never be regenerated for a pending registration.
/// </summary>
public enum MailboxProvisioningStatus
{
    Provisioned,
    PendingApproval,
}
