namespace Percolator.Domain.Delivery.ValueObjects;

/// <summary>
/// Delivery semantics for a single dispatch. <see cref="Ephemeral"/> marks content that must
/// never be persisted beyond its TTL; <see cref="Urgent"/> requests immediate relay dispatch
/// over batched/background delivery.
/// </summary>
public readonly record struct DeliveryFlags(bool Ephemeral = false, bool Urgent = true)
{
    /// <summary>Default: non-ephemeral, urgent dispatch.</summary>
    public static DeliveryFlags Standard => new(Ephemeral: false, Urgent: true);

    /// <summary>Non-ephemeral, non-urgent dispatch eligible for batching.</summary>
    public static DeliveryFlags Background => new(Ephemeral: false, Urgent: false);

    /// <summary>
    /// Ephemeral, urgent dispatch. Named <c>Disappearing</c> because C# forbids a static member
    /// sharing the positional property name <c>Ephemeral</c>.
    /// </summary>
    public static DeliveryFlags Disappearing => new(Ephemeral: true, Urgent: true);
}
