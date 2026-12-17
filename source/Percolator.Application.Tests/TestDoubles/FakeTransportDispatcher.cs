using Percolator.Application.Delivery;
using Percolator.Application.Delivery.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;

namespace Percolator.Application.Tests.TestDoubles;

public sealed class FakeTransportDispatcher : ITransportDispatcher
{
    public bool ShouldSucceed { get; set; } = true;
    public List<OutboxJob> DispatchedJobs { get; } = [];
    public List<IReadOnlyList<OutboxJob>> DispatchedBatches { get; } = [];

    /// <summary>When non-null, the next multi-device dispatch reports this mismatch, then clears.</summary>
    public MismatchedDeviceSet? MismatchToReturnOnce { get; set; }
    public int MultiDeviceDispatchCount { get; private set; }

    public ValueTask<DomainResult> SendAsync(OutboxJob job, CancellationToken ct = default)
    {
        DispatchedJobs.Add(job);
        if (ShouldSucceed)
        {
            return ValueTask.FromResult(DomainResult.Success());
        }

        return ValueTask.FromResult(DomainResult.Failure(new DomainError("TRANSPORT_ERROR", "Simulated network failure.")));
    }

    public ValueTask<DomainResult<MismatchedDeviceSet?>> SendMultiDeviceAsync(
        IReadOnlyList<OutboxJob> deviceJobs,
        CancellationToken ct = default)
    {
        MultiDeviceDispatchCount++;
        DispatchedBatches.Add(deviceJobs.ToArray());
        foreach (var job in deviceJobs)
        {
            DispatchedJobs.Add(job);
        }

        if (!ShouldSucceed)
        {
            return ValueTask.FromResult(DomainResult<MismatchedDeviceSet?>.Failure(
                new DomainError("TRANSPORT_ERROR", "Simulated network failure.")));
        }

        var mismatch = MismatchToReturnOnce;
        MismatchToReturnOnce = null;
        return ValueTask.FromResult(DomainResult<MismatchedDeviceSet?>.Success(mismatch));
    }

    public ValueTask<DomainResult<MultiRecipientEnqueueOutcome>> SendGroupAsync(
        OutboxJob job,
        CancellationToken ct = default)
    {
        DispatchedJobs.Add(job);
        if (!ShouldSucceed)
        {
            return ValueTask.FromResult(DomainResult<MultiRecipientEnqueueOutcome>.Failure(
                new DomainError("TRANSPORT_ERROR", "Simulated network failure.")));
        }

        return ValueTask.FromResult(DomainResult<MultiRecipientEnqueueOutcome>.Success(
            new MultiRecipientEnqueueOutcome([], [])));
    }
}
