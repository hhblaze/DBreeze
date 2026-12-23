#if NET472 || NETSTANDARD2_1 || NETCOREAPP2_0
/* 
  Copyright (C) 2012 dbreeze.tiesky.com / Alex Solovyov / Ivars Sudmalis.
  It's free software for those who think that it should be free.
*/

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;

namespace DBreeze.Utils
{
    /// <summary>
    /// Thread-Safe Concurrent MultiKeySortedDictionary where key is a Tuple with more than one key.
    /// Optimized for .NET 8. Uses ReaderWriterLockSlim for concurrent reads and exclusive writes.
    /// </summary>
    /// <typeparam name="TKey">Must be an ITuple (ValueTuple)</typeparam>
    /// <typeparam name="TValue">The value type</typeparam>
    public class MultiKeyConcurrentSortedDictionary<TKey, TValue> : IDisposable where TKey : ITuple
    {
#if DBREEZE_MULTIKEY
        private SortedDictionary<object, object> _dict = new();
#else
        private readonly SortedDictionary<object, object> _dict = new();
#endif
        private readonly ReaderWriterLockSlim _lock = new(LockRecursionPolicy.NoRecursion);

        private int _dimension = -1;
        private long _count = 0;

        private readonly TKey _defaultKey = default!;
#if DBREEZE_MULTIKEY
        private static Func<List<object>, TKey> _impl => MultiKeyPath<TKey>.Reader.Value;
#else
        private Func<List<object>, TKey> _impl = null!;
#endif

        public MultiKeyConcurrentSortedDictionary()
        {            
#if DBREEZE_MULTIKEY
            _ = _impl;
#else
            MultiKeyDictionary.CreateDeconstructDelegate(_defaultKey.Length, _defaultKey.GetType(), ref _impl);
#endif
        }

        /// <summary>
        /// Total count of elements in the dictionary.
        /// </summary>
        public long Count
        {
            get
            {
                _lock.EnterReadLock();
                try { return _count; }
                finally { _lock.ExitReadLock(); }
            }
        }

        public byte[]? Serialize()
        {
#if DBREEZE_MULTIKEY
            // The codec owns enumeration and can retain the result or call this dictionary.
            var serialize = MultiKeyDictionary.ByteArraySerializator;
            return serialize == null ? null : serialize(GetAll());
#else
            if (MultiKeyDictionary.ByteArraySerializator == null) return null;

            _lock.EnterReadLock();
            try
            {
                var dataToSerialize = GetAllObjInternal().Select(r => ((TKey)_impl(r), (TValue)r[^1]));
                return MultiKeyDictionary.ByteArraySerializator(dataToSerialize);
            }
            finally
            {
                _lock.ExitReadLock();
            }
#endif

        }

        public void Deserialize(byte[] data)
        {
#if DBREEZE_MULTIKEY
            var items = MultiKeyPath<TKey>.Decode<TValue>(data);
            if (items == null) return;

            // Run user code before taking the write lock. The replacement is private.
            using var replacement = new MultiKeyConcurrentSortedDictionary<TKey, TValue>();
            foreach (var (key, value) in items)
                replacement.AddInternal(key, value);

            _lock.EnterWriteLock();
            try
            {
                _dict = replacement._dict;
                _dimension = replacement._dimension;
                _count = replacement._count;
            }
            finally { _lock.ExitWriteLock(); }
#else
            if (MultiKeyDictionary.ByteArrayDeSerializator == null) return;

            var items = (IEnumerable<(TKey, TValue)>)MultiKeyDictionary.ByteArrayDeSerializator(data, typeof(IEnumerable<(TKey, TValue)>));

            _lock.EnterWriteLock();
            try
            {
                ClearInternal();
                foreach (var (key, value) in items)
                {
                    AddInternal(key, value);
                }
            }
            finally
            {
                _lock.ExitWriteLock();
            }
#endif

        }

        public void Add(TKey keys, TValue value)
        {
            _lock.EnterWriteLock();
            try { AddInternal(keys, value); }
            finally { _lock.ExitWriteLock(); }
        }

        private void AddInternal(TKey keys, TValue value)
        {
            int tp = keys.Length;

            if (_dimension > -1 && tp != _dimension)
                throw new ArgumentException($"Key dimension is {_dimension}");

            if (_dimension == -1 && tp == 0)
                throw new ArgumentException("Keys are not supplied");

            SortedDictionary<object, object> currentDict = _dict;

            for (int i = 0; i < tp; i++)
            {
                var skt = keys[i] ?? throw new ArgumentNullException(nameof(keys), "Unsupported key type NULL");

                if (!currentDict.TryGetValue(skt, out var obj))
                {
                    if (i == tp - 1)
                    {
                        currentDict[skt] = value!;
                        _count++;
                    }
                    else
                    {
#if DBREEZE_MULTIKEY
                        currentDict[skt] = MultiKeyPath<TKey>.Branch(keys, i + 1, tp, value!, sorted: true, concurrent: true);
                        _count++;
                        _dimension = tp;
                        return;
#else
                        var newDict = new SortedDictionary<object, object>();
                        currentDict[skt] = newDict;
                        currentDict = newDict;
#endif
                    }
                }
                else
                {
                    if (i == tp - 1)
                        currentDict[skt] = value!; // Update existing
                    else
                        currentDict = (SortedDictionary<object, object>)obj;
                }
            }

            if (_dimension == -1)
                _dimension = tp;
        }

        /// <summary>
        /// Returns a snapshot of all elements. 
        /// Materialized to a List to prevent locking the dictionary during external iteration.
        /// </summary>
        public IReadOnlyList<(TKey, TValue)> GetAll()
        {
            _lock.EnterReadLock();
            try
            {
#if DBREEZE_MULTIKEY
                var rows = new List<(TKey, TValue)>(checked((int)_count));
                if (_count != 0)
                    CopyRows(_dict, new List<object>(_dimension), rows);
                return rows;
#else
                return GetAllObjInternal()
                    .Select(el => ((TKey)_impl(el), (TValue)el[^1]))
                    .ToList();
#endif

            }
            finally
            {
                _lock.ExitReadLock();
            }
        }

#if DBREEZE_MULTIKEY
        // One path for the whole traversal. Only completed key/value pairs escape the lock.
        private void CopyRows(SortedDictionary<object, object> node, List<object> path,
            List<(TKey, TValue)> rows)
        {
            foreach (var pair in node)
            {
                path.Add(pair.Key);
                if (path.Count == _dimension)
                    rows.Add((_impl(path), (TValue)pair.Value));
                else
                    CopyRows((SortedDictionary<object, object>)pair.Value, path, rows);
                path.RemoveAt(path.Count - 1);
            }
        }
#endif

        private IEnumerable<List<object>> GetAllObjInternal()
        {
            if (_dimension > -1)
            {
                List<object> l = new();
                foreach (var el in GetRecursInternal(_dict, 1, l))
                {
                    l.Add(el);
                    yield return l;
                    l.RemoveAt(l.Count - 1);
                }
            }
        }

        /// <summary>
        /// Returns a snapshot of elements matching the start keys.
        /// </summary>
        public IReadOnlyList<(TKey, TValue)> GetByKeyStart(params object[] keys)
        {
            _lock.EnterReadLock();
            try
            {
                return GetByKeyStartInternal(keys).ToList();
            }
            finally
            {
                _lock.ExitReadLock();
            }
        }

        private IEnumerable<(TKey, TValue)> GetByKeyStartInternal(object[] keys)
        {
            if (keys == null || keys.Length == 0)
            {
                foreach (var el in GetAllObjInternal())
                {
                    yield return ((TKey)_impl(el), (TValue)el[^1]);
                }
            }
            else if (_dimension == keys.Length)
            {
                if (TryGetValueInternal(out var getRes, keys))
                {
                    List<object> l = new(keys);
                    l.Add(getRes!);
                    yield return ((TKey)_impl(l), (TValue)getRes!);
                }
            }
#if DBREEZE_MULTIKEY
            else if (keys.Length < _dimension)
#else
            else if (_dimension > -1)
#endif
            {
                List<object> l = new();
                foreach (var el in GetRecursByKeyStartInternal(_dict, 1, l, keys))
                {
                    l.Add(el);
                    yield return ((TKey)_impl(l), (TValue)el);
                    l.RemoveAt(l.Count - 1);
                }
            }
        }

        public void Clear()
        {
            _lock.EnterWriteLock();
            try { ClearInternal(); }
            finally { _lock.ExitWriteLock(); }
        }

        private void ClearInternal()
        {
            _dict.Clear();
            _dimension = -1;
            _count = 0;
        }

        public bool Contains(TKey keys)
        {
            _lock.EnterReadLock();
            try
            {
                if (_dimension == -1) return false;
                if (keys.Length != _dimension) throw new ArgumentException($"Key dimension is {_dimension}");

                var objArray = new object[keys.Length];
                for (int i = 0; i < keys.Length; i++) objArray[i] = keys[i]!;

                return TryGetValueInternal(out object? _, objArray);
            }
            finally
            {
                _lock.ExitReadLock();
            }
        }

        public void Remove(TKey keys)
        {
            var obj = new object[keys.Length];
            for (int i = 0; i < keys.Length; i++) obj[i] = keys[i]!;
            Remove(obj);
        }

        public void Remove(params object[] keys)
        {
            _lock.EnterWriteLock();
            try
            {
#if DBREEZE_MULTIKEY
                MultiKeyPath<TKey>.ValidateRemoval(keys);
                if (_dimension == -1) return;
#else
                if (_dimension == -1) return;
                if (keys.Length > _dimension) throw new ArgumentException($"Key dimension is {_dimension}");
#endif

                SortedDictionary<object, object> currentDict = _dict;
                int tp = keys.Length;

                for (int i = 0; i < tp; i++)
                {
                    var skt = keys[i] ?? throw new ArgumentNullException(nameof(keys), "Unsupported key type NULL");

                    if (i == tp - 1)
                    {
                        int removedQuantity = 1;

                        if (_defaultKey.Length != keys.Length)
                        {
                            removedQuantity = GetByKeyStartInternal(keys).Count();
                        }

                        int cdLen = currentDict.Count;
                        currentDict.Remove(skt);
                        if (cdLen != currentDict.Count)
                            _count -= removedQuantity;

                        break;
                    }

                    if (!currentDict.TryGetValue(skt, out var obj)) return;
                    currentDict = (SortedDictionary<object, object>)obj;
                }

                if (_dict.Count == 0) _dimension = -1;
            }
            finally
            {
                _lock.ExitWriteLock();
            }
        }

        public TValue this[TKey keys]
        {
            get => Get(keys)!;
            set => Add(keys, value);
        }

        public TValue? Get(TKey keys)
        {
            TryGetValue(keys, out var result);
            return result;
        }

        public bool TryGetValue(TKey keys, out TValue? result)
        {
            _lock.EnterReadLock();
            try
            {
                if (_dimension == -1 || keys.Length != _dimension)
                {
                    result = default;
                    return false;
                }

                var obj = new object[keys.Length];
                for (int i = 0; i < keys.Length; i++) obj[i] = keys[i]!;

                bool success = TryGetValueInternal(out object? internalResult, obj);
                result = success ? (TValue)internalResult! : default;
                return success;
            }
            finally
            {
                _lock.ExitReadLock();
            }
        }

        private bool TryGetValueInternal(out object? result, params object[] keys)
        {
            SortedDictionary<object, object> currentDict = _dict;
            int tp = keys.Length;

            for (int i = 0; i < tp; i++)
            {
                var skt = keys[i];

                if (!currentDict.TryGetValue(skt, out var obj))
                {
                    result = default;
                    return false;
                }

                if (i == tp - 1)
                {
                    result = obj;
                    return true;
                }

                currentDict = (SortedDictionary<object, object>)obj;
            }

            result = default;
            return false;
        }

        private IEnumerable<object> GetRecursByKeyStartInternal(SortedDictionary<object, object> di, int dim, List<object> l, object[] keys)
        {
            SortedDictionary<object, object> subDi = di;

            while (dim <= keys.Length)
            {
                if (_dimension != dim)
                {
                    var skt = keys[dim - 1];
                    if (!subDi.TryGetValue(skt, out var objSubDi))
                        yield break;

                    l.Add(keys[dim - 1]);
                    dim++;
                    subDi = (SortedDictionary<object, object>)objSubDi;
                }
                else break;
            }

            foreach (var el in subDi)
            {
                l.Add(el.Key);

                if (_dimension == dim)
                {
                    yield return el.Value;
                    l.RemoveAt(l.Count - 1);
                }
                else
                {
                    foreach (var el1 in GetRecursByKeyStartInternal((SortedDictionary<object, object>)el.Value, dim + 1, l, keys))
                        yield return el1;

                    l.RemoveAt(l.Count - 1);
                }
            }
        }

        private IEnumerable<object> GetRecursInternal(SortedDictionary<object, object> di, int dim, List<object> l)
        {
            foreach (var el in di)
            {
                l.Add(el.Key);

                if (_dimension == dim)
                {
                    yield return el.Value;
                    l.RemoveAt(l.Count - 1);
                }
                else
                {
                    foreach (var el1 in GetRecursInternal((SortedDictionary<object, object>)el.Value, dim + 1, l))
                        yield return el1;

                    l.RemoveAt(l.Count - 1);
                }
            }
        }

        public void Dispose()
        {
            _lock?.Dispose();
        }
    }
}
#endif