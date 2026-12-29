namespace Percolator.ApplicationIntegrationTests.Harness;

using System;

/// <summary>
/// Mutable <see cref="TimeProvider"/> for harness components that take the BCL
/// abstraction (e.g. <c>RelayPendingRegistrationPruner</c>) — lets a test
/// fast-forward the clock so freshly wire-created rows sweep as stale without
/// direct database mutation.
/// </summary>
public sealed class MutableTimeProvider : TimeProvider
{
    private DateTimeOffset _utcNow;

    public MutableTimeProvider(DateTimeOffset utcNow) => _utcNow = utcNow;

    public override DateTimeOffset GetUtcNow() => _utcNow;

    public void Advance(TimeSpan by) => _utcNow += by;
}
