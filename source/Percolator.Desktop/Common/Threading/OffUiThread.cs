namespace Percolator.Desktop.Common.Threading;

using Avalonia.Threading;

/// <summary>
/// Dispatcher-aware offload boundary. Microsoft.Data.Sqlite's *Async APIs run synchronously
/// under the hood, so vault-backed service calls invoked from ViewModels execute their
/// SQLCipher work on the UI thread. Wrapping the call in <see cref="RunAsync"/> hops onto
/// the ThreadPool when the caller carries the <see cref="AvaloniaSynchronizationContext"/>
/// (installed by Avalonia on the UI thread); callers without UI affinity — nested service
/// calls, background workers, test runners — run inline with zero extra scheduling overhead.
/// </summary>
internal static class OffUiThread
{
    public static bool ShouldOffload =>
        SynchronizationContext.Current is AvaloniaSynchronizationContext;

    public static Task RunAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
        ShouldOffload ? Task.Run(() => work(ct), ct) : work(ct);

    public static Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) =>
        ShouldOffload ? Task.Run(() => work(ct), ct) : work(ct);

    public static Task<T> RunCpuAsync<T>(Func<T> work, CancellationToken ct = default) =>
        ShouldOffload ? Task.Run(work, ct) : Task.FromResult(work());
}
