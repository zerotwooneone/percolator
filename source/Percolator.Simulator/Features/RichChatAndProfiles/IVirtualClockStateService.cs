using System;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Common;
using R3;

namespace Percolator.Simulator.Features.RichChatAndProfiles;

internal interface IVirtualClockStateService : IDateTimeProvider
{
    ReadOnlyReactiveProperty<DateTimeOffset> CurrentUtcNow { get; }
    void AdvanceTime(TimeSpan delta);
    Task AdvanceTimeAsync(TimeSpan delta, CancellationToken ct = default);
    void Reset();
    Task ResetAsync(CancellationToken ct = default);
}
