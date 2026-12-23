using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;

namespace DBreeze.LianaTrie
{
    /// <summary>
    /// Process-local cache of immutable committed generation-node images.  It is deliberately
    /// internal: cache policy must not become part of DBreeze's public or persisted contract.
    /// </summary>
    internal static class CommittedReadNodeCacheRegistry
    {
        private static readonly ConditionalWeakTable<DBreezeConfiguration, CommittedReadNodeCacheManager>
            Managers = new ConditionalWeakTable<DBreezeConfiguration, CommittedReadNodeCacheManager>();
        private const int CounterStripes = 64;
        private const int CounterStride = 8; // one 64-byte cache line per stripe
        private static readonly long[] Hits = new long[CounterStripes * CounterStride];
        private static readonly long[] Misses = new long[CounterStripes * CounterStride];
        private static long _retainedBytes;

        internal static CommittedReadNodeTableCache Attach(LTrie tree)
        {
            // MEMORY selected by a rule uses the same local storage and
            // committed read epochs as MEMORY selected on the engine.
            if (tree == null || tree.Storage.TrieSettings.AlternativeTableStorageType is not
                (DBreezeConfiguration.eStorage.DISK or DBreezeConfiguration.eStorage.MEMORY))
                return null;

            DBreezeConfiguration configuration = tree.Storage.DbreezeConfiguration;
            return configuration == null ? null : Managers.GetValue(configuration,
                static _ => new CommittedReadNodeCacheManager()).CreateTableCache(tree);
        }

        internal static void RecordHit() =>
            Interlocked.Increment(ref Hits[(Environment.CurrentManagedThreadId &
                (CounterStripes - 1)) * CounterStride]);
        internal static void RecordMiss() =>
            Interlocked.Increment(ref Misses[(Environment.CurrentManagedThreadId &
                (CounterStripes - 1)) * CounterStride]);
        internal static void ChangeRetained(long bytes) => Interlocked.Add(ref _retainedBytes, bytes);
        internal static long[] GetDiagnostics() => new[]
        {
            Sum(Hits),
            Sum(Misses),
            Interlocked.Read(ref _retainedBytes),
        };

        private static long Sum(long[] counters)
        {
            long sum = 0;
            for (int index = 0; index < counters.Length; index += CounterStride)
                sum += Volatile.Read(ref counters[index]);
            return sum;
        }
    }

    internal sealed class CommittedReadNodeCacheManager
    {
        internal const long ConfigurationLimitBytes = 64L * 1024 * 1024;
        internal const long TableLimitBytes = 8L * 1024 * 1024;

        private readonly object _sync = new object();
        private CommittedReadNodeCacheEntry _globalHead;
        private CommittedReadNodeCacheEntry _globalTail;
        private int _globalCount;
        private long _retainedBytes;

        internal CommittedReadNodeTableCache CreateTableCache(LTrie tree)
        {
            lock (_sync)
            {
                while (_retainedBytes + CommittedReadNodeTableCache.HotFrontBytes >
                    ConfigurationLimitBytes && _globalCount != 0)
                    EvictGlobalOldest();
                if (_retainedBytes + CommittedReadNodeTableCache.HotFrontBytes >
                    ConfigurationLimitBytes)
                    return null;

                _retainedBytes += CommittedReadNodeTableCache.HotFrontBytes;
                CommittedReadNodeCacheRegistry.ChangeRetained(
                    CommittedReadNodeTableCache.HotFrontBytes);
                return new CommittedReadNodeTableCache(this, tree);
            }
        }

        internal void Admit(CommittedReadNodeTableCache table, CommittedReadNodeCacheKey key,
            CommittedReadNode node)
        {
            lock (_sync)
            {
                if (!table.CanAdmitUnderLock(key))
                    return;

                var entry = new CommittedReadNodeCacheEntry(table, key, node);
                if (!table.TryAdd(entry))
                    return;

                entry.GlobalPrevious = _globalTail;
                if (_globalTail == null)
                    _globalHead = entry;
                else
                    _globalTail.GlobalNext = entry;
                _globalTail = entry;
                _globalCount++;
                _retainedBytes += entry.Weight;
                CommittedReadNodeCacheRegistry.ChangeRetained(entry.Weight);
                table.Enqueue(entry);

                while (table.RetainedBytes > TableLimitBytes)
                    table.EvictOldest();
                while (_retainedBytes > ConfigurationLimitBytes)
                    EvictGlobalOldest();
            }
        }

        internal void AdvanceEpoch(CommittedReadNodeTableCache table, long epoch)
        {
            lock (_sync)
                table.AdvanceEpochUnderLock(epoch);
        }

        internal void DisposeTable(CommittedReadNodeTableCache table)
        {
            lock (_sync)
                table.DisposeUnderLock();
        }

        internal void Released(CommittedReadNodeCacheEntry entry)
        {
            UnlinkGlobal(entry);
            _retainedBytes -= entry.Weight;
            CommittedReadNodeCacheRegistry.ChangeRetained(-entry.Weight);
        }

        internal void ReleaseTableFront()
        {
            _retainedBytes -= CommittedReadNodeTableCache.HotFrontBytes;
            CommittedReadNodeCacheRegistry.ChangeRetained(
                -CommittedReadNodeTableCache.HotFrontBytes);
        }

        private void EvictGlobalOldest()
        {
            while (_globalCount != 0)
            {
                CommittedReadNodeCacheEntry entry = _globalHead;
                if (entry.Table.Remove(entry))
                    return;
                UnlinkGlobal(entry);
            }
        }

        // All FIFO mutations run under _sync. A retired entry may still be held by a reader;
        // sever its links so that reader cannot keep the other cache entries alive.
        private void UnlinkGlobal(CommittedReadNodeCacheEntry entry)
        {
            if (entry.GlobalPrevious == null)
                _globalHead = entry.GlobalNext;
            else
                entry.GlobalPrevious.GlobalNext = entry.GlobalNext;
            if (entry.GlobalNext == null)
                _globalTail = entry.GlobalPrevious;
            else
                entry.GlobalNext.GlobalPrevious = entry.GlobalPrevious;
            entry.GlobalPrevious = null;
            entry.GlobalNext = null;
            _globalCount--;
        }
    }

    internal sealed class CommittedReadNodeTableCache : IDisposable
    {
        private const int AdmissionSlots = 4096;
        private const int AdmissionPageSize = 64;
        private const int HotFrontSlots = 256;
        internal const int HotFrontBytes = HotFrontSlots * 8;

        private readonly CommittedReadNodeCacheManager _manager;
        private readonly LTrie _tree;
        private ConcurrentDictionary<CommittedReadNodeCacheKey, CommittedReadNodeCacheEntry> _entries;
        private CommittedReadNodeCacheEntry _orderHead;
        private CommittedReadNodeCacheEntry _orderTail;
        private int _orderCount;
        private readonly bool _nested;
        private Array _admission;
        private const int SmallTableRecords = 256;
        private long _firstAdmissionTag;
        private CommittedReadNodeCacheEntry[] _hotFront;
        private long _latestEpoch = Int64.MinValue;
        private long _retainedBytes;
        private int _disposed;

        internal CommittedReadNodeTableCache(CommittedReadNodeCacheManager manager, LTrie tree)
        {
            _manager = manager;
            _tree = tree;
            _nested = tree?.Storage.TrieSettings.IsNestedTable == true;
        }

        // Called under the manager lock only when a second visit admits a node.
        // Publish the front last so readers can also use the dictionary.
        private void InitializeLookup()
        {
            // The manager already serializes writes. Dictionary reads are lock-free.
            // Estimate dense 256-way levels and cap the initial capacity.
            var root = _tree?.rn;
            ulong count = root == null ? 0 : Volatile.Read(ref root.RecordsCount);
            int capacity = 4 + (int)Math.Min(count >> 8, (ulong)HotFrontSlots);
            _entries = new ConcurrentDictionary<CommittedReadNodeCacheKey, CommittedReadNodeCacheEntry>(
                concurrencyLevel: 1, capacity: capacity);
            Volatile.Write(ref _hotFront, new CommittedReadNodeCacheEntry[HotFrontSlots]);
        }

        internal bool IsDisposed => Volatile.Read(ref _disposed) != 0;
        internal long RetainedBytes => _retainedBytes + HotFrontBytes;

        internal CommittedReadNode GetOrLoad(long epoch, ulong pointer)
        {
            if (IsDisposed)
                return CommittedReadNode.Load(_tree, pointer);

            long observedEpoch = Volatile.Read(ref _latestEpoch);
            if (epoch > observedEpoch)
                _manager.AdvanceEpoch(this, epoch);

            var key = new CommittedReadNodeCacheKey(epoch, pointer);
            var front = Volatile.Read(ref _hotFront);
            if (front != null)
            {
                int hotSlot = key.HotHash & (HotFrontSlots - 1);
                CommittedReadNodeCacheEntry cached = Volatile.Read(ref front[hotSlot]);
                if ((cached == null || Volatile.Read(ref cached.Removed) != 0 ||
                     !cached.Key.Equals(key)) &&
                    _entries.TryGetValue(key, out cached))
                    Volatile.Write(ref front[hotSlot], cached);

                if (cached != null && Volatile.Read(ref cached.Removed) == 0 &&
                    cached.Key.Equals(key))
                {
                    CommittedReadNodeCacheRegistry.RecordHit();
                    return cached.Node;
                }
            }

            CommittedReadNodeCacheRegistry.RecordMiss();
            CommittedReadNode loaded = CommittedReadNode.Load(_tree, pointer);

            // A fixed-size lock-free doorkeeper implements second-hit admission without retaining
            // a dictionary entry for one-pass traversals.
            long tag = key.AdmissionTag;
            if (ExchangeAdmissionTag(tag) == tag && epoch >= Volatile.Read(ref _latestEpoch))
                _manager.Admit(this, key, loaded);

            return loaded;
        }

        private long ExchangeAdmissionTag(long tag)
        {
            int slot = (int)((ulong)tag & (AdmissionSlots - 1));

            // The first nonzero tag also identifies its slot in this epoch.
            // Keep it inline so a one-node table needs no pages across commits.
            long first = Volatile.Read(ref _firstAdmissionTag);
            while (first == 0 || (first & (AdmissionSlots - 1)) == slot)
            {
                long observed = Interlocked.CompareExchange(ref _firstAdmissionTag, tag, first);
                if (observed == first)
                    return first;
                first = observed;
            }

            Array storage = Volatile.Read(ref _admission) ?? AllocateAdmission();
            if (storage is long[] tags)
                return Interlocked.Exchange(ref tags[slot], tag);

            var pages = (long[][])storage;
            var entries = LazyInitializer.EnsureInitialized(ref pages[slot / AdmissionPageSize],
                static () => new long[AdmissionPageSize]);
            return Interlocked.Exchange(ref entries[slot % AdmissionPageSize], tag);
        }

        private Array AllocateAdmission()
        {
            // The writer's count is only a sizing hint. Competing readers must all
            // use the winning layout for the lifetime of this cache, even after growth.
            var root = _tree?.rn;
            Array storage = _nested || (root != null && Volatile.Read(ref root.RecordsCount) <= SmallTableRecords)
                ? new long[AdmissionSlots / AdmissionPageSize][]
                : new long[AdmissionSlots];
            return Interlocked.CompareExchange(ref _admission, storage, null) ?? storage;
        }

        private void ClearAdmission()
        {
            Interlocked.Exchange(ref _firstAdmissionTag, 0);
            Array storage = Volatile.Read(ref _admission);
            if (storage == null)
                return;
            if (storage is long[] tags)
            {
                Array.Clear(tags);
                return;
            }

            var pages = (long[][])storage;
            foreach (long[] page in pages)
                if (page != null)
                    Array.Clear(page);
        }

        // A newer epoch may have retired this node while the reader waited for the lock.
        internal bool CanAdmitUnderLock(CommittedReadNodeCacheKey key) =>
            !IsDisposed && key.Epoch >= _latestEpoch && (_entries == null || !_entries.ContainsKey(key));

        internal bool TryAdd(CommittedReadNodeCacheEntry entry)
        {
            if (IsDisposed)
                return false;
            if (_hotFront == null)
                InitializeLookup();
            if (!_entries.TryAdd(entry.Key, entry))
                return false;
            _retainedBytes += entry.Weight;
            Volatile.Write(ref _hotFront[entry.Key.HotHash & (HotFrontSlots - 1)], entry);
            return true;
        }

        internal void Enqueue(CommittedReadNodeCacheEntry entry)
        {
            entry.TablePrevious = _orderTail;
            if (_orderTail == null)
                _orderHead = entry;
            else
                _orderTail.TableNext = entry;
            _orderTail = entry;
            _orderCount++;
        }

        internal void EvictOldest()
        {
            while (_orderCount != 0)
            {
                CommittedReadNodeCacheEntry entry = _orderHead;
                if (Remove(entry))
                    return;
                UnlinkTable(entry);
            }
        }

        internal bool Remove(CommittedReadNodeCacheEntry entry)
        {
            if (Interlocked.Exchange(ref entry.Removed, 1) != 0)
                return false;
            if (!_entries.TryRemove(entry.Key, out CommittedReadNodeCacheEntry actual) ||
                !ReferenceEquals(actual, entry))
                return false;

            _retainedBytes -= entry.Weight;
            UnlinkTable(entry);
            int hotIndex = entry.Key.HotHash & (HotFrontSlots - 1);
            Interlocked.CompareExchange(ref _hotFront[hotIndex], null, entry);
            _manager.Released(entry);
            return true;
        }

        private void UnlinkTable(CommittedReadNodeCacheEntry entry)
        {
            if (entry.TablePrevious == null)
                _orderHead = entry.TableNext;
            else
                entry.TablePrevious.TableNext = entry.TableNext;
            if (entry.TableNext == null)
                _orderTail = entry.TablePrevious;
            else
                entry.TableNext.TablePrevious = entry.TablePrevious;
            entry.TablePrevious = null;
            entry.TableNext = null;
            _orderCount--;
        }

        internal void AdvanceEpochUnderLock(long epoch)
        {
            if (epoch <= _latestEpoch)
                return;

            _latestEpoch = epoch;
            while (_orderCount != 0)
                EvictOldest();
            ClearAdmission();
        }

        internal void DisposeUnderLock()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            while (_orderCount != 0)
                EvictOldest();
            _entries?.Clear();
            if (_hotFront != null)
                Array.Clear(_hotFront);
            ClearAdmission();
            _manager.ReleaseTableFront();
        }

        public void Dispose() => _manager.DisposeTable(this);
    }

    internal readonly struct CommittedReadNodeCacheKey : IEquatable<CommittedReadNodeCacheKey>
    {
        internal CommittedReadNodeCacheKey(long epoch, ulong pointer)
        {
            Epoch = epoch;
            Pointer = pointer;
        }

        internal long Epoch { get; }
        internal ulong Pointer { get; }
        internal long AdmissionTag
        {
            get
            {
                ulong mixed = Pointer ^ unchecked((ulong)Epoch * 11400714819323198485UL);
                mixed ^= mixed >> 33;
                mixed *= 0xff51afd7ed558ccdUL;
                mixed ^= mixed >> 33;
                long tag = unchecked((long)mixed);
                return tag == 0 ? 1 : tag;
            }
        }

        internal int HotHash
        {
            get
            {
                ulong mixed = Pointer ^ unchecked((ulong)Epoch * 0x9e3779b97f4a7c15UL);
                return unchecked((int)(mixed ^ (mixed >> 32)));
            }
        }

        public bool Equals(CommittedReadNodeCacheKey other) =>
            Epoch == other.Epoch && Pointer == other.Pointer;
        public override bool Equals(object obj) => obj is CommittedReadNodeCacheKey other && Equals(other);
        public override int GetHashCode() => HotHash;
    }

    internal sealed class CommittedReadNodeCacheEntry
    {
        internal CommittedReadNodeCacheEntry(CommittedReadNodeTableCache table,
            CommittedReadNodeCacheKey key, CommittedReadNode node)
        {
            Table = table;
            Key = key;
            Node = node;
            // x64: immutable node object (40), entry including both FIFO link pairs (88),
            // and ConcurrentDictionary node (56). The link array is in node.RetainedBytes.
            // Fixed table arrays and dictionary bucket capacity are outside this entry estimate.
            Weight = node.RetainedBytes + 184;
        }

        internal CommittedReadNodeTableCache Table { get; }
        internal CommittedReadNodeCacheKey Key { get; }
        internal CommittedReadNode Node { get; }
        internal int Weight { get; }
        internal int Removed;
        internal CommittedReadNodeCacheEntry GlobalPrevious;
        internal CommittedReadNodeCacheEntry GlobalNext;
        internal CommittedReadNodeCacheEntry TablePrevious;
        internal CommittedReadNodeCacheEntry TableNext;
    }

    /// <summary>Dense immutable node image. High bit marks a value link; zero means absent.</summary>
    internal sealed class CommittedReadNode
    {
        private const ulong ValueLinkMask = 1UL << 63;
        private readonly ulong[] _links;

        internal readonly ulong Pointer;

        private readonly int _first;

        private CommittedReadNode(ulong pointer, int first, ulong[] links)
        {
            _first = first;
            Pointer = pointer;
            _links = links;
        }

        internal int RetainedBytes => 24 + (_links.Length * sizeof(ulong));

        internal static CommittedReadNode Load(LTrie tree, ulong pointer)
        {
            ushort pointerLength = tree.Storage.TrieSettings.POINTER_LENGTH;
            byte[] pointerBytes = PointerToBytes(pointer, pointerLength);
            int maximumLength = 2 + pointerLength + (256 * (pointerLength + 2));
            byte[] compact = tree.Cache.GenerationNodeRead(true, pointerBytes, maximumLength);
            if (compact == null || compact.Length == 0)
                return new CommittedReadNode(pointer, 0, Array.Empty<ulong>());
            if (compact.Length < pointerLength ||
                (compact.Length - pointerLength) % (pointerLength + 2) != 0)
                throw new InvalidDataException("Malformed committed LTrie generation node.");

            ulong valuePointer = ReadPointer(compact, 0, pointerLength);
            // Only keep the occupied interval of child labels. The terminal
            // value uses label 256, one past all byte labels.
            int step = pointerLength + 2;
            int first = 256;
            int last = valuePointer == 0 ? -1 : 256;
            for (int offset = pointerLength; offset < compact.Length; offset += step)
            {
                first = Math.Min(first, compact[offset]);
                last = Math.Max(last, compact[offset]);
            }

            var links = last < first ? Array.Empty<ulong>() : new ulong[last - first + 1];
            if (valuePointer != 0)
                links[256 - first] = valuePointer | ValueLinkMask;

            for (int offset = pointerLength; offset < compact.Length; offset += step)
            {
                ulong childPointer = ReadPointer(compact, offset + 2, pointerLength);
                if (childPointer == 0)
                    continue;
                links[compact[offset] - first] = childPointer |
                    (compact[offset + 1] == 1 ? ValueLinkMask : 0UL);
            }
            return new CommittedReadNode(pointer, first, links);
        }

        internal bool TryGet(int kid, out ulong pointer, out bool linkToNode)
        {
            int index = kid - _first;
            ulong encoded = (uint)index < (uint)_links.Length ? _links[index] : 0;
            pointer = encoded & ~ValueLinkMask;
            linkToNode = (encoded & ValueLinkMask) == 0;
            return pointer != 0;
        }

        internal static ulong ReadPointer(byte[] bytes, int offset, int length)
        {
            if (length == 5)
                return ((ulong)bytes[offset] << 32) |
                    BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset + 1, 4));
            ulong value = 0;
            for (int index = 0; index < length; index++)
                value = (value << 8) | bytes[offset + index];
            return value;
        }

        internal static byte[] PointerToBytes(ulong pointer, int length)
        {
            byte[] bytes = GC.AllocateUninitializedArray<byte>(length);
            if (length == 5)
            {
                bytes[0] = (byte)(pointer >> 32);
                BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(1), (uint)pointer);
                return bytes;
            }

            for (int index = length - 1; index >= 0; index--)
            {
                bytes[index] = (byte)pointer;
                pointer >>= 8;
            }
            return bytes;
        }
    }
}
