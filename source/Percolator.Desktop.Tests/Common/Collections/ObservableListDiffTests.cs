// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/implementation-plan.md [DESK-18] before modifying this file.

namespace Percolator.Desktop.Tests.Common.Collections;

using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Desktop.Common.Collections;

/// <summary>
/// Verifies [DESK-18] §4: <see cref="ObservableListDiff.SyncInPlace{TItem,TKey}"/> reconciles
/// observable lists with minimal change events, preserving item identity for surviving rows.
/// </summary>
[TestFixture]
public sealed class ObservableListDiffTests
{
    private sealed record Row(int Key, string Value);

    private sealed class MutableRow
    {
        public int Key { get; set; }
        public string Value { get; set; } = string.Empty;
    }

    [Test]
    public void EmptyToPopulated_InsertsAll()
    {
        var target = new ObservableCollection<Row>();
        var desired = new[] { new Row(1, "a"), new Row(2, "b") };

        ObservableListDiff.SyncInPlace(target, desired, r => r.Key);

        target.Should().Equal(desired);
    }

    [Test]
    public void PopulatedToEmpty_Clears()
    {
        var target = new ObservableCollection<Row> { new(1, "a"), new(2, "b") };

        ObservableListDiff.SyncInPlace(target, new List<Row>(), r => r.Key);

        target.Should().BeEmpty();
    }

    [Test]
    public void UnchangedOrder_FiresNoCollectionChangedEvents()
    {
        var target = new ObservableCollection<Row> { new(1, "a"), new(2, "b") };
        var events = new List<NotifyCollectionChangedEventArgs>();
        target.CollectionChanged += (_, e) => events.Add(e);

        ObservableListDiff.SyncInPlace(target, new[] { new Row(1, "a"), new Row(2, "b") }, r => r.Key);

        events.Should().BeEmpty("identical snapshots are a no-op");
    }

    [Test]
    public void MutableItems_UpdateInPlace_PreservesReference()
    {
        var existing = new MutableRow { Key = 1, Value = "old" };
        var target = new ObservableCollection<MutableRow> { existing };

        ObservableListDiff.SyncInPlace(
            target,
            new[] { new MutableRow { Key = 1, Value = "new" } },
            r => r.Key,
            (e, d) => e.Value = d.Value);

        target.Should().HaveCount(1);
        target[0].Should().BeSameAs(existing);
        target[0].Value.Should().Be("new");
    }

    [Test]
    public void RecordItems_ReplaceOnlyWhenValueUnequal()
    {
        var unchanged = new Row(1, "a");
        var stale = new Row(2, "old");
        var target = new ObservableCollection<Row> { unchanged, stale };

        ObservableListDiff.SyncInPlace(
            target,
            new[] { new Row(1, "a"), new Row(2, "new") },
            r => r.Key);

        target[0].Should().BeSameAs(unchanged, "equal records keep identity for selection/drag state");
        target[1].Value.Should().Be("new");
        target[1].Should().NotBeSameAs(stale);
    }

    [Test]
    public void SingleItemInsertion_InsertsAtDesiredIndex()
    {
        var target = new ObservableCollection<Row> { new(1, "a"), new(3, "c") };

        ObservableListDiff.SyncInPlace(target, new[] { new Row(1, "a"), new Row(2, "b"), new Row(3, "c") }, r => r.Key);

        target.Select(r => r.Key).Should().Equal(1, 2, 3);
    }

    [Test]
    public void SingleItemRemoval_RemovesByKey()
    {
        var target = new ObservableCollection<Row> { new(1, "a"), new(2, "b"), new(3, "c") };

        ObservableListDiff.SyncInPlace(target, new[] { new Row(1, "a"), new Row(3, "c") }, r => r.Key);

        target.Select(r => r.Key).Should().Equal(1, 3);
    }

    [Test]
    public void Reorder_MovesItemsToDesiredOrder()
    {
        var target = new ObservableCollection<Row> { new(1, "a"), new(2, "b"), new(3, "c") };

        ObservableListDiff.SyncInPlace(target, new[] { new Row(3, "c"), new Row(1, "a"), new Row(2, "b") }, r => r.Key);

        target.Select(r => r.Key).Should().Equal(3, 1, 2);
    }

    [Test]
    public void MixedChanges_ReconcileFully()
    {
        var keep = new Row(1, "a");
        var target = new ObservableCollection<Row> { keep, new Row(2, "b"), new Row(4, "d") };
        var desired = new[] { new Row(4, "d"), new Row(1, "a"), new Row(5, "e") };

        ObservableListDiff.SyncInPlace(target, desired, r => r.Key);

        target.Should().Equal(desired);
        target[1].Should().BeSameAs(keep);
    }

    [Test]
    public void DuplicateKeysInDesired_Throws()
    {
        var target = new ObservableCollection<Row>();
        var desired = new[] { new Row(1, "a"), new Row(1, "b") };

        var act = () => ObservableListDiff.SyncInPlace(target, desired, r => r.Key);

        act.Should().Throw<ArgumentException>();
    }

    [Test]
    public void DuplicateKeysInTarget_ReconcileToDesired()
    {
        var target = new ObservableCollection<Row> { new(1, "a"), new(1, "a"), new(2, "b") };
        var desired = new[] { new Row(1, "a"), new Row(2, "b") };

        ObservableListDiff.SyncInPlace(target, desired, r => r.Key);

        target.Should().Equal(desired);
    }

    [Test]
    public void MoveWithUpdateExisting_KeepsInstanceAndCopiesState()
    {
        var keep = new MutableRow { Key = 1, Value = "old" };
        var target = new ObservableCollection<MutableRow> { new() { Key = 2, Value = "b" }, keep };
        var desired = new[] { new MutableRow { Key = 1, Value = "new" }, new MutableRow { Key = 2, Value = "b" } };

        ObservableListDiff.SyncInPlace(target, desired, r => r.Key, (e, d) => e.Value = d.Value);

        target[0].Should().BeSameAs(keep);
        keep.Value.Should().Be("new");
    }
}
