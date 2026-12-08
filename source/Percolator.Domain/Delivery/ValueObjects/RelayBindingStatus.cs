namespace Percolator.Domain.Delivery.ValueObjects;

/// <summary>
/// Operational status of a relay mailbox binding.
/// Active bindings are actively provisioned, maintained with OPKs, and drained.
/// Inactive bindings are retained in the vault but silenced from network traffic.
/// </summary>
public enum RelayBindingStatus
{
    Active = 1,
    Inactive = 2
}
