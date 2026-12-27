namespace Percolator.Desktop.Common.Collections;

/// <summary>
/// Keyed in-place reconciliation for observable lists ([DESK-18]). Mutates an existing
/// <see cref="IList{T}"/> to match a desired snapshot with the minimal set of
/// insert/remove/move operations — never a full <c>Clear()</c> unless the desired list is
/// empty — so bound controls keep their visual containers, selection, hover and drag state.
/// </summary>
internal static class ObservableListDiff
{
    /// <summary>
    /// Brings <paramref name="target"/> into agreement with <paramref name="desired"/> keyed by
    /// <paramref name="keySelector"/>. Items present in <paramref name="target"/> whose key is absent
    /// from <paramref name="desired"/> are removed; new keys are inserted at their desired index;
    /// surviving items are moved to their desired position and optionally updated via
    /// <paramref name="updateExisting"/>.
    /// </summary>
    /// <param name="updateExisting">
    /// For mutable items: invoked as (existing, desired) to copy properties in place.
    /// For immutable record items: pass null — the element is replaced only when record
    /// value-equality reports a change, preserving object identity for unchanged rows.
    /// </param>
    public static void SyncInPlace<TItem, TKey>(
        IList<TItem> target,
        IReadOnlyList<TItem> desired,
        Func<TItem, TKey> keySelector,
        Action<TItem, TItem>? updateExisting = null)
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(desired);
        ArgumentNullException.ThrowIfNull(keySelector);

        if (desired.Count == 0)
        {
            if (target.Count > 0)
            {
                target.Clear();
            }
            return;
        }

        var existingByKey = new Dictionary<TKey, TItem>();
        foreach (var item in target)
        {
            existingByKey[keySelector(item)] = item;
        }

        var desiredKeys = new HashSet<TKey>();
        foreach (var item in desired)
        {
            desiredKeys.Add(keySelector(item));
        }

        for (var i = target.Count - 1; i >= 0; i--)
        {
            if (!desiredKeys.Contains(keySelector(target[i])))
            {
                target.RemoveAt(i);
            }
        }

        for (var i = 0; i < desired.Count; i++)
        {
            var wanted = desired[i];
            var wantedKey = keySelector(wanted);
            if (!existingByKey.TryGetValue(wantedKey, out var existing))
            {
                target.Insert(i, wanted);
                continue;
            }

            var previous = existing;
            if (updateExisting is not null)
            {
                updateExisting(existing, wanted);
            }
            else if (!EqualityComparer<TItem>.Default.Equals(existing, wanted))
            {
                existing = wanted;
            }

            if (i >= target.Count || !EqualityComparer<TKey>.Default.Equals(keySelector(target[i]), wantedKey))
            {
                var currentIndex = target.IndexOf(previous);
                target.RemoveAt(currentIndex);
                target.Insert(i, existing);
            }
            else if (!ReferenceEquals(target[i], existing))
            {
                target[i] = existing;
            }
        }
    }
}
