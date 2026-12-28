namespace Percolator.Desktop.Common.Threading;

using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

/// <summary>
/// Commit-phase counterpart to <see cref="OffUiThread"/>: marshals observable-state
/// mutations onto the Avalonia UI thread so bound <c>ObservableList&lt;T&gt;</c> / INPC
/// notifications are raised in lockstep with the mutation itself.
/// <para>
/// <see cref="ObservableCollections"/>'s
/// <c>SynchronizationContextCollectionEventDispatcher</c> mutates the synchronized view
/// synchronously on the calling thread and only <em>posts</em> the collection-changed
/// notification to the UI thread. Mutating an <c>ObservableList&lt;T&gt;</c> from a
/// ThreadPool thread therefore lets a UI consumer observe the post-mutation state and
/// then replay the queued delta events on top of it (duplicate entries, torn indices).
/// Committing mutations on the UI thread makes the dispatcher fire notifications
/// synchronously inline, keeping list and notification atomic with respect to readers.
/// </para>
/// <para>
/// Async continuations are not enough: <c>.ConfigureAwait(true)</c> only resumes on the
/// UI thread when the method was <em>entered</em> there — a method invoked from a
/// background event-bus subscriber has no UI context to resume on. Invoke
/// <see cref="RunAsync(Action, CancellationToken)"/> at every observable-state commit
/// boundary instead; it is a cheap synchronous call on the UI thread already, and runs
/// inline when no desktop lifetime exists (headless unit tests).
/// </para>
/// </summary>
internal static class OnUiThread
{
    /// <summary>True when the calling code is already on the Avalonia UI thread.</summary>
    public static bool IsUiThread =>
        Dispatcher.UIThread.CheckAccess();

    /// <summary>
    /// True when a live Avalonia desktop dispatcher exists (real app), false when
    /// <see cref="Application"/> is absent or the lifetime is headless / unit-test —
    /// the exact inverse condition used by <see cref="OffUiThread"/>.
    /// </summary>
    private static bool HasLiveUiDispatcher =>
        Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime;

    /// <summary>Runs <paramref name="work"/> on the UI thread and completes when it finishes.</summary>
    public static Task RunAsync(Action work, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(work);

        if (IsUiThread || !HasLiveUiDispatcher)
        {
            if (ct.IsCancellationRequested)
            {
                return Task.FromCanceled(ct);
            }

            work();
            return Task.CompletedTask;
        }

        return Dispatcher.UIThread.InvokeAsync(work, DispatcherPriority.Default, ct).GetTask();
    }

    /// <summary>Runs <paramref name="work"/> on the UI thread and returns its result.</summary>
    public static Task<T> RunAsync<T>(Func<T> work, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(work);

        if (IsUiThread || !HasLiveUiDispatcher)
        {
            if (ct.IsCancellationRequested)
            {
                return Task.FromCanceled<T>(ct);
            }

            return Task.FromResult(work());
        }

        return Dispatcher.UIThread.InvokeAsync(work, DispatcherPriority.Default, ct).GetTask();
    }

    /// <summary>
    /// Queues <paramref name="work"/> on the UI thread without awaiting completion — for
    /// <c>void</c> commit sites where an awaited <see cref="RunAsync(Action, CancellationToken)"/>
    /// would leave an unobserved <see cref="Task"/> if the callback threw.
    /// </summary>
    public static void Post(Action work)
    {
        ArgumentNullException.ThrowIfNull(work);

        if (IsUiThread || !HasLiveUiDispatcher)
        {
            work();
            return;
        }

        Dispatcher.UIThread.Post(work);
    }
}
