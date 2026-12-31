// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

using System.Collections.Generic;

namespace Percolator.Desktop.Common.Collections;

/// <summary>
/// Thread-safe bounded least-recently-used map for lossless read-through caches that hold
/// large payloads (e.g. decrypted avatar PNGs). <see cref="TryGet"/> promotes the entry to
/// most-recently-used; <see cref="Set"/> evicts the least-recently-used entry once capacity
/// is exceeded. All operations are O(1) under a single lock.
/// </summary>
public sealed class BoundedLruCache<TKey, TValue> where TKey : notnull
{
    private readonly object _gate = new();
    private readonly int _maxEntries;
    private readonly LinkedList<KeyValuePair<TKey, TValue>> _lru = new();
    private readonly Dictionary<TKey, LinkedListNode<KeyValuePair<TKey, TValue>>> _index;

    public BoundedLruCache(int maxEntries)
    {
        if (maxEntries <= 0)
        {
            throw new System.ArgumentOutOfRangeException(nameof(maxEntries), "Capacity must be positive.");
        }

        _maxEntries = maxEntries;
        _index = new Dictionary<TKey, LinkedListNode<KeyValuePair<TKey, TValue>>>(maxEntries);
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _index.Count;
            }
        }
    }

    public bool TryGet(TKey key, out TValue value)
    {
        lock (_gate)
        {
            if (_index.TryGetValue(key, out var node))
            {
                _lru.Remove(node);
                _lru.AddLast(node);
                value = node.Value.Value;
                return true;
            }
        }

        value = default!;
        return false;
    }

    public void Set(TKey key, TValue value)
    {
        lock (_gate)
        {
            if (_index.TryGetValue(key, out var existing))
            {
                _lru.Remove(existing);
            }

            _index[key] = _lru.AddLast(new KeyValuePair<TKey, TValue>(key, value));
            while (_lru.Count > _maxEntries)
            {
                var evicted = _lru.First!;
                _lru.RemoveFirst();
                _index.Remove(evicted.Value.Key);
            }
        }
    }

    public bool Remove(TKey key)
    {
        lock (_gate)
        {
            if (!_index.Remove(key, out var node))
            {
                return false;
            }

            _lru.Remove(node);
            return true;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _index.Clear();
            _lru.Clear();
        }
    }
}
