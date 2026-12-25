/* 
  Copyright (C) 2012 dbreeze.tiesky.com / Alex Solovyov / Ivars Sudmalis.
  It's free software for those who think that it should be free.
*/

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using DBreeze.Utils;
using DBreeze.DataTypes;

namespace DBreeze.LianaTrie
{
    /// <summary>
    /// Represents a bound to the LTrie nested tables coordinator.
    /// 1. Gets ability to remember Inserted Tables to perform cascade commit.
    /// 2. Rebind internal root-start if 2 or more horizontal tables are inserted into 1 value during one transaction (value expand case)
    /// </summary>
    internal class NestedTablesCoordinator:IDisposable
    {
        /// <summary>
        /// Key is a pointer to the full value, then in the value new Dictionary
        /// where key is root_start
        /// </summary>
        Dictionary<ulong, Dictionary<long, NestedTableInternal>> _nestedTables = new Dictionary<ulong, Dictionary<long, NestedTableInternal>>();
        public DbReaderWriterLock Sync_NestedTables = new DbReaderWriterLock();

        Dictionary<byte[], ulong> _nestedTblsViaKeys =
            new Dictionary<byte[], ulong>(ByteArrayEqualityComparer.Instance);

        private sealed class ByteArrayEqualityComparer : IEqualityComparer<byte[]>
        {
            internal static readonly ByteArrayEqualityComparer Instance = new ByteArrayEqualityComparer();

            public bool Equals(byte[] x, byte[] y)
            {
                if (ReferenceEquals(x, y))
                    return true;
                if (x == null || y == null)
                    return false;

                return x.AsSpan().SequenceEqual(y);
            }

            public int GetHashCode(byte[] value)
            {
                ArgumentNullException.ThrowIfNull(value);

                HashCode hash = new HashCode();
                hash.AddBytes(value);
                return hash.ToHashCode();
            }
        }

        private int countNested = 0;
        private int _disposed = 0;
        private List<NestedTableInternal> _deferredClosedTables = null;
        private int _commitCycleCompletionPending = 0;
        // Detached parents must not commit into storage now owned by a replacement.
        // Keep only the first set of slots per key until the master decides the cycle.
        private Dictionary<byte[], Dictionary<long, NestedTableInternal>> _removedParents;

        /// <summary>
        /// Will be taken into consideration only from MasterTrie.
        /// Set up to -1 after Commit and Rollback, Set To Thread id when tran.InsertTable is called
        /// using this flag we will be able to regulate returns (based on useCache or not for nested Tables)
        /// </summary>
        internal volatile int ModificationThreadId = -1;

        internal object lock_nestedTblAccess = new object();

        /// <summary>
        /// LTrie makes in case of InsertTable call
        /// </summary>
        /// <param name="nestedTable"></param>
        internal void AddNestedTable(ref byte[] key, ulong fullValueStart, long rootStart, NestedTableInternal nestedTable,
            uint offset, ushort rootSize, LTrieRow expandedRow, bool committedRead)
        {
            Sync_NestedTables.EnterWriteLock();
            try
            {

                // A reader opening a sibling during a pending deletion still
                // belongs to the original parent, even if a replacement exists.
                if (committedRead && _removedParents != null && _removedParents.TryGetValue(key, out var removed))
                {
                    var first = removed.Values.GetEnumerator();
                    nestedTable.BindIdentity(fullValueStart, first.MoveNext()
                        ? first.Current.StructuralKey : (byte[])key.Clone());
                    nestedTable.ParentRemoved = true;
                    removed.Add(rootStart, nestedTable);
                    return;
                }

                if (committedRead && _renameHistory != null &&
                    _renameHistory.TryGetValue(fullValueStart, out var history) && history == null)
                {
                    // First observer of the replaced parent arrived after ChangeKey.
                    // Keep the old slot separate from the writer at the same address.
                    var identity = (byte[])key.Clone();
                    nestedTable.BindIdentity(fullValueStart, identity);
                    nestedTable.ParentRemoved = true;
                    _removedParents ??= new(ByteArrayEqualityComparer.Instance);
                    _removedParents.Add(identity, new() { [rootStart] = nestedTable });
                    return;
                }

                byte[] hash = key;
                byte[] identityKey = key;

                ulong ptr = 0;

                _nestedTblsViaKeys.TryGetValue(hash, out ptr);

                if (ptr == 0)
                {
                    identityKey = (byte[])key.Clone();
                    _nestedTblsViaKeys.Add(identityKey, fullValueStart);
                }

                Dictionary<long, NestedTableInternal> dict = null;

                _nestedTables.TryGetValue(fullValueStart, out dict);

                if (ptr != 0 && dict == null)
                    identityKey = (byte[])key.Clone();
                if (ptr != 0 && dict != null)
                {
                    foreach (KeyValuePair<long, NestedTableInternal> existingTable in dict)
                    {
                        identityKey = existingTable.Value.StructuralKey;
                        break;
                    }
                }

                // A slot first opened after expansion can still belong to the
                // original value. Record its old address before this cycle ends.
                if (expandedRow != null && expandedRow.ValueStartPointer >= 0)
                {
                    ulong original = expandedRow.CheckedRecordPointer.DynamicLength_To_UInt64_BigEndian();
                    if (original != fullValueStart)
                    {
                        var moved = TrackMove(identityKey, original, null);
                        if (moved.Parent == original)
                        {
                            moved.ValueStart = expandedRow.ValueStartPointer;
                            moved.Length = expandedRow.ValueFullLength;
                        }
                    }
                }
                else if (_movedRoots != null && _movedRoots.TryGetValue(key, out var old) &&
                    old.ContainsSlot(fullValueStart, offset, rootSize))
                {
                    identityKey = old.Key;
                    old.Remember(offset, nestedTable);
                }
                nestedTable.BindIdentity(fullValueStart, identityKey);
                if (committedRead && nestedTable.ParentHasPendingChanges &&
                    (_movedRoots == null || !_movedRoots.ContainsKey(key)))
                    nestedTable.CheckPublishedParent = true;

                if (dict == null)
                {
                    Dictionary<long, NestedTableInternal> d = new Dictionary<long, NestedTableInternal>();
                    d.Add(rootStart, nestedTable);
                    _nestedTables.Add(fullValueStart, d);
                    countNested++;
                }
                else
                {
                    NestedTableInternal dit = null;
                    dict.TryGetValue(rootStart, out dit);
                    if (dit == null)
                    {
                        _nestedTables[fullValueStart].Add(rootStart, nestedTable);
                    }
                    //else all ok, skip
                }


            }
            catch
            {
                //CASCADE
                throw;
            }
            finally
            {
                Sync_NestedTables.ExitWriteLock();
            }
                     
           
        }

        //Nested tables with open handles remain coordinated across commit/rollback so readers can cross the
        //transaction boundary safely. A clean table is detached when its last handle closes. A dirty table whose
        //last handle closes is retained until the master transaction completes, then detached and disposed.

        /// <summary>
        /// Committing nested tables
        /// </summary>
        internal void TransactionalCommitFinished()
        {
            System.Threading.Interlocked.Exchange(ref _commitCycleCompletionPending, 1);

            Sync_NestedTables.EnterReadLock();
            try
            {                
                foreach (var nt in _nestedTables)
                {
                    foreach (var dit in nt.Value)
                    {
                        dit.Value.TransactionalCommitFinished();
                    }
                }

            }
            catch
            {
                //CASCADE
                throw;
            }
            finally
            {
                Sync_NestedTables.ExitReadLock();
            }

        }

        /// <summary>
        /// Committing nested tables
        /// </summary>
        internal void Commit()
        {
            System.Threading.Interlocked.Exchange(ref _commitCycleCompletionPending, 1);

            Sync_NestedTables.EnterReadLock();
            try
            {
                foreach (var nt in _nestedTables)
                {
                    foreach (var dit in nt.Value)
                    {
                        dit.Value.Commit();
                    }
                }

                //_nestedTables.Clear();
                //countNested = 0;
            }
            catch
            {
                //CASCADE
                throw;
            }
            finally
            {
                Sync_NestedTables.ExitReadLock();
            }

        }

        /// <summary>
        /// Transactional Commit Nested
        /// </summary>
        internal void TransactionalCommit()
        {
            System.Threading.Interlocked.Exchange(ref _commitCycleCompletionPending, 1);
            Sync_NestedTables.EnterReadLock();
            try
            {
                foreach (var nt in _nestedTables)
                {
                    foreach (var dit in nt.Value)
                    {
                        dit.Value.TransactionalCommit();
                    }
                }

                //_nestedTables.Clear();
                //countNested = 0;
            }
            catch
            {
                //CASCADE
                throw;
            }
            finally
            {
                Sync_NestedTables.ExitReadLock();
            }

        }

        // The first expansion unlinks the old dictionary. Retain it until
        // Commit or Rollback, even when the value moves more than once.
        private Dictionary<byte[], MovedRoots> _movedRoots;

        // Indexed by the committed record address. A null value means that the
        // destination was replaced and may now share its address with the draft.
        private Dictionary<ulong, MovedRoots> _renameHistory;

        private sealed class MovedRoots
        {
            internal byte[] Key;
            internal ulong Parent;
            internal long ValueStart;
            internal uint Length;
            internal Dictionary<long, NestedTableInternal> Slots;

            internal bool ContainsSlot(ulong address, uint offset, ushort rootSize) =>
                Parent != address && (ulong)offset + rootSize <= Length;

            internal void Remember(uint offset, NestedTableInternal table)
            {
                Slots ??= new Dictionary<long, NestedTableInternal>();
                Slots[ValueStart + offset] = table;
            }
        }

        private MovedRoots TrackMove(byte[] key, ulong parent, Dictionary<long, NestedTableInternal> slots)
        {
            _movedRoots ??= new(ByteArrayEqualityComparer.Instance);
            if (!_movedRoots.TryGetValue(key, out var move))
            {
                move = new MovedRoots { Key = key, Parent = parent, Slots = slots };
                _movedRoots.Add(key, move);
            }
            return move;
        }

        private void RestoreMovedRoots()
        {
            if (_movedRoots == null)
                return;

            Sync_NestedTables.EnterWriteLock();
            try
            {
                foreach (var (key, old) in _movedRoots)
                {
                    if (old.Slots == null)
                        continue;
                    // Normally the original dictionary can be put back as-is. Another
                    // reader may have opened a different slot at the old address.
                    _nestedTables.TryGetValue(old.Parent, out var existing);
                    bool restored = false;
                    foreach (var (root, child) in old.Slots)
                    {
                        if (!child.CoordinatorOwned || !ReferenceEquals(child.StructuralKey, key))
                        {
                            old.Slots.Remove(root);
                            continue;
                        }

                        ulong current = child.FullValueStart;
                        var slots = _nestedTables[current];
                        slots.Remove(child.RootStart);
                        if (slots.Count == 0)
                        {
                            _nestedTables.Remove(current);
                            countNested--;
                        }

                        child.SetNewRootStart(old.Parent, root - child.SlotOffset, old.Key);
                        existing?.Add(root, child);
                        restored = true;
                    }
                    if (!restored)
                        continue;
                    if (existing == null)
                    {
                        _nestedTables.Add(old.Parent, old.Slots);
                        countNested++;
                    }
                    if (!ReferenceEquals(key, old.Key))
                        _nestedTblsViaKeys.Remove(key);
                    _nestedTblsViaKeys[old.Key] = old.Parent;
                }
                _movedRoots = null;
            }
            finally
            {
                Sync_NestedTables.ExitWriteLock();
            }
        }

        internal void Rollback(LTrieRootNode parent)
        {
            System.Threading.Interlocked.Exchange(ref _commitCycleCompletionPending, 1);
            RestoreBindings(parent);
            Sync_NestedTables.EnterReadLock();
            try
            {
                foreach (var nt in _nestedTables)
                {
                    foreach (var dit in nt.Value)
                    {
                        dit.Value.Rollback();
                    }
                }

                //_nestedTables.Clear();
                //countNested = 0;
            }
            catch
            {
                //CASCADE
                throw;
            }
            finally
            {
                Sync_NestedTables.ExitReadLock();
            }

        }

        /// <summary>
        /// Transactional Rollback nested
        /// </summary>
        internal void TransactionalRollback(LTrieRootNode parent)
        {
            System.Threading.Interlocked.Exchange(ref _commitCycleCompletionPending, 1);
            RestoreBindings(parent);
            Sync_NestedTables.EnterReadLock();
            try
            {
                foreach (var nt in _nestedTables)
                {
                    foreach (var dit in nt.Value)
                    {
                        dit.Value.TransactionalRollback();
                    }
                }

            }
            catch
            {
                //CASCADE
                throw;
            }
            finally
            {
                Sync_NestedTables.ExitReadLock();
            }

        }

        // Completes one commit/rollback cycle. It does not end the public Transaction and deliberately
        // keeps nested tables with open handles coordinated for the next write epoch.
        internal void CommitCycleFinished()
        {
            System.Threading.Interlocked.Exchange(ref _commitCycleCompletionPending, 0);
            _renameHistory = null;
            _movedRoots = null;
            if (_removedParents != null)
                FinishRemovedParents();
            ReleaseDeferredClosedTables();
        }


        // A rename also replaces the old destination, even when only that
        // parent has open children. Detach its slots before reusing its address.
        internal void ChangeKey(byte[] oldKey, byte[] newKey, byte[] link, bool updated, LTrieWriteCache cache)
        {
            if (!updated && System.Threading.Volatile.Read(ref countNested) == 0)
                return;

            Sync_NestedTables.EnterWriteLock();
            try
            {
                ulong address = link.DynamicLength_To_UInt64_BigEndian();
                if (updated)
                    (_renameHistory ??= new()).TryAdd(address, null);
                _nestedTblsViaKeys.TryGetValue(oldKey, out ulong source);
                if (_nestedTblsViaKeys.TryGetValue(newKey, out ulong replaced) && replaced != source)
                    RemoveParent(newKey, replaced);
                if (source == 0)
                    return;

                // The new key may be a terminal (including the empty key).
                // A lazy lookup of a terminal has a link but no value offset.
                if (!cache.ReadKeyMatches(false, address, newKey, out long valueStart, out _, out _, out _))
                    throw new System.IO.InvalidDataException("Missing destination record after ChangeKey.");

                var slots = _nestedTables[source];
                var entries = slots.Values.GetEnumerator();
                if (!entries.MoveNext())
                    return;
                byte[] identity = (byte[])newKey.Clone();
                var original = entries.Current.StructuralKey;
                var move = TrackMove(original, source, slots);
                (_renameHistory ??= new()).TryAdd(move.Parent, move);
                _movedRoots.Remove(original);
                _movedRoots[identity] = move;

                var destination = new Dictionary<long, NestedTableInternal>(slots.Count);
                foreach (var child in slots.Values)
                    destination.Add(child.SetNewRootStart(address, valueStart, identity), child);

                _nestedTables.Remove(source);
                _nestedTables.Add(address, destination);
                _nestedTblsViaKeys.Remove(oldKey);
                _nestedTblsViaKeys.Add(identity, address);
            }
            finally
            {
                Sync_NestedTables.ExitWriteLock();
            }
        }

        internal void MoveNestedTablesRootStart(ref byte[] key, ulong idNewFullValueStart, long valueStart, bool wasUpdated)
        {
            Sync_NestedTables.EnterWriteLock();
            try
            {
                byte[] hash = key;

                ulong ptr = 0;  //old fullValueStart

                _nestedTblsViaKeys.TryGetValue(hash, out ptr);

                if (!wasUpdated)
                    _movedRoots?.Remove(key);
                if (ptr == 0)
                    return;     //didn't find such row in manipulations

                // A new row with the same key may be shorter. Its predecessor's
                // slots must never be written relative to the new value address.
                if (!wasUpdated)
                {
                    // A reader may have registered the original value between
                    // deletion and recreation. Keep it until the cycle ends.
                    RemoveParent(key, ptr);
                    return;
                }

                _nestedTblsViaKeys[hash] = idNewFullValueStart;


                if (!_nestedTables.ContainsKey(idNewFullValueStart))
                {
                    _nestedTables.Add(idNewFullValueStart, new Dictionary<long, NestedTableInternal>());
                }
                else
                    return;

                Dictionary<long, NestedTableInternal> dict = null;

                _nestedTables.TryGetValue(ptr, out dict);
                                               

                bool first = true;
                foreach (var d in dict)
                {
                    if (first)
                    {
                        TrackMove(d.Value.StructuralKey, ptr, dict);
                        first = false;
                    }
                    long rootStart = d.Value.SetNewRootStart(idNewFullValueStart, valueStart, null);
                    _nestedTables[idNewFullValueStart].Add(rootStart, d.Value);
                }
                              

                _nestedTables.Remove(ptr);
            }
            catch
            {
                //CASCADE
                throw;
            }
            finally
            {
                Sync_NestedTables.ExitWriteLock();
            }
        }

        



        /// <summary>
        /// Returns null if table is not in the coordinator, otherwise returns reference to the table
        /// </summary>
        internal NestedTableInternal GetTable(byte[] key, ulong fullValueStart, long rootStart, bool forWrite, uint offset, ushort rootSize, bool committedRead, bool startsNewSlots)
        {
            if (forWrite)
                Sync_NestedTables.EnterWriteLock();
            else
                Sync_NestedTables.EnterReadLock();
            try
            {
                // A value shorter than one root cannot own any of the published
                // slots. A reader can arrive before or after this first extension.
                // Keep its parent distinct even when the record address is reused.
                if (startsNewSlots)
                {
                    if (_nestedTblsViaKeys.TryGetValue(key, out ulong priorAddress))
                        RemoveParent(key, priorAddress);
                    _removedParents ??= new(ByteArrayEqualityComparer.Instance);
                    if (!_removedParents.ContainsKey(key))
                        _removedParents.Add((byte[])key.Clone(), new());
                }

                // A rollback can restore the old row address. A subsequent move must
                // follow the writer's current row, not a previous draft or a reader.
                if (forWrite && _nestedTblsViaKeys.TryGetValue(key, out ulong previous) && previous != fullValueStart)
                    _nestedTblsViaKeys[key] = fullValueStart;

                // A concurrent reader can still be on the committed record
                // while the writer has unlinked it or is building a replacement.
                if (committedRead && _removedParents != null &&
                    _removedParents.TryGetValue(key, out var removed))
                    return removed.TryGetValue(rootStart, out var pending) &&
                        pending.FullValueStart == fullValueStart ? pending : null;

                if (committedRead && _renameHistory != null &&
                    _renameHistory.TryGetValue(fullValueStart, out var history))
                {
                    if (history == null)
                        return null;
                    if (history.Slots != null && history.Slots.TryGetValue(rootStart, out var source) &&
                        source.CoordinatorOwned && ByteArrayEqualityComparer.Instance.Equals(key, history.Key))
                        return source;
                }

                if (_nestedTables.TryGetValue(fullValueStart, out var slots) &&
                    slots.TryGetValue(rootStart, out var child))
                    return child;

                // A reader may still address the committed parent while a writer
                // is expanding it. Do not register another tree for that slot.
                if (!forWrite && _movedRoots is { } moves &&
                    moves.TryGetValue(key, out var old) && old.Parent == fullValueStart &&
                    old.Slots != null && old.Slots.TryGetValue(rootStart, out var moved) && moved.CoordinatorOwned &&
                    ByteArrayEqualityComparer.Instance.Equals(key, moved.StructuralKey))
                    return moved;

                // Another reader may have registered the original slot first, after
                // the expansion. Share its tree with the writer and remember the move.
                if (forWrite && _movedRoots != null && _movedRoots.TryGetValue(key, out var prior) &&
                    prior.ContainsSlot(fullValueStart, offset, rootSize) &&
                    _nestedTables.TryGetValue(prior.Parent, out var original) &&
                    original.Remove(prior.ValueStart + offset, out var live))
                {
                    if (original.Count == 0)
                    {
                        _nestedTables.Remove(prior.Parent);
                        countNested--;
                    }
                    if (slots == null)
                    {
                        slots = new Dictionary<long, NestedTableInternal>();
                        _nestedTables.Add(fullValueStart, slots);
                        _nestedTblsViaKeys[prior.Key] = fullValueStart;
                        countNested++;
                    }
                    live.SetNewRootStart(fullValueStart, rootStart - offset, prior.Key);
                    slots.Add(rootStart, live);
                    prior.Remember(offset, live);
                    return live;
                }
                return null;
            }
            finally
            {
                if (forWrite)
                    Sync_NestedTables.ExitWriteLock();
                else
                    Sync_NestedTables.ExitReadLock();
            }
            
           
        }


        internal void CloseAll()
        {
            //quantity open reads
            uint qor = 0;
            lock (this.lock_nestedTblAccess)
            {
                Sync_NestedTables.EnterWriteLock();
                try
                {
                    foreach (var ntByKey in _nestedTblsViaKeys)
                    {
                        foreach (var ntByRoot in _nestedTables[ntByKey.Value])
                        {
                            qor = --ntByRoot.Value.quantityOpenReads;

                            if (qor > 0)
                                continue;

                            System.Diagnostics.Debug.WriteLine("Closing");
                        }
                    }
                }
                finally
                {
                    Sync_NestedTables.ExitWriteLock();
                }
            }
        }

        public void CloseTable(NestedTableInternal nestedTable)
        {
            NestedTableInternal tableToDispose = null;

            lock (this.lock_nestedTblAccess)
            {
                // Opening and closing handles already share this monitor. Only
                // the last release can change registration or dispose the trie.
                if (nestedTable.quantityOpenReads > 1)
                {
                    nestedTable.quantityOpenReads--;
                    return;
                }

                Sync_NestedTables.EnterWriteLock();
                try
                {
                    if (!nestedTable.CoordinatorOwned)
                        return;

                    if (nestedTable.quantityOpenReads == 0)
                        return;

                    uint qor = --nestedTable.quantityOpenReads;

                    if (qor > 0 || nestedTable.ParentRemoved)
                        return;

                    if (nestedTable.IsModified ||
                        System.Threading.Interlocked.CompareExchange(ref _commitCycleCompletionPending, 0, 0) != 0)
                    {
                        if (!nestedTable.ClosePending)
                        {
                            nestedTable.ClosePending = true;
                            if (_deferredClosedTables == null)
                                _deferredClosedTables = new List<NestedTableInternal>();
                            _deferredClosedTables.Add(nestedTable);
                        }
                        return;
                    }

                    nestedTable.ClosePending = false;
                    if (DetachNestedTable(nestedTable))
                        tableToDispose = nestedTable;

                }
                finally
                {
                    Sync_NestedTables.ExitWriteLock();
                }
            }

            if (tableToDispose != null)
                tableToDispose.Dispose();
        }

        private void ReleaseDeferredClosedTables()
        {
            List<NestedTableInternal> tablesToDispose = null;

            lock (this.lock_nestedTblAccess)
            {
                Sync_NestedTables.EnterWriteLock();
                try
                {
                    if (_deferredClosedTables == null)
                        return;

                    List<NestedTableInternal> stillDeferred = null;
                    foreach (NestedTableInternal nestedTable in _deferredClosedTables)
                    {
                        if (!nestedTable.ClosePending)
                            continue;

                        if (nestedTable.quantityOpenReads > 0)
                        {
                            nestedTable.ClosePending = false;
                            continue;
                        }

                        if (nestedTable.IsModified)
                        {
                            if (stillDeferred == null)
                                stillDeferred = new List<NestedTableInternal>();
                            stillDeferred.Add(nestedTable);
                            continue;
                        }

                        nestedTable.ClosePending = false;
                        if (DetachNestedTable(nestedTable))
                        {
                            if (tablesToDispose == null)
                                tablesToDispose = new List<NestedTableInternal>();
                            tablesToDispose.Add(nestedTable);
                        }
                    }

                    _deferredClosedTables = stillDeferred;
                }
                finally
                {
                    Sync_NestedTables.ExitWriteLock();
                }
            }

            DisposeNestedTables(tablesToDispose);
        }

        private bool DetachNestedTable(NestedTableInternal nestedTable)
        {
            ulong fullValueStart = nestedTable.FullValueStart;
            long rootStart = nestedTable.RootStart;
            Dictionary<long, NestedTableInternal> dict = null;
            NestedTableInternal registeredTable = null;

            if (!_nestedTables.TryGetValue(fullValueStart, out dict) ||
                !dict.TryGetValue(rootStart, out registeredTable) ||
                !Object.ReferenceEquals(registeredTable, nestedTable))
            {
                dict = null;
                foreach (KeyValuePair<ulong, Dictionary<long, NestedTableInternal>> byPointer in _nestedTables)
                {
                    foreach (KeyValuePair<long, NestedTableInternal> byRoot in byPointer.Value)
                    {
                        if (Object.ReferenceEquals(byRoot.Value, nestedTable))
                        {
                            fullValueStart = byPointer.Key;
                            rootStart = byRoot.Key;
                            dict = byPointer.Value;
                            break;
                        }
                    }

                    if (dict != null)
                        break;
                }
            }

            if (dict == null)
            {
                nestedTable.DetachFromCoordinator();
                return false;
            }

            dict.Remove(rootStart);
            if (dict.Count == 0)
            {
                _nestedTables.Remove(fullValueStart);

                bool keyRemoved = nestedTable.StructuralKey != null &&
                    _nestedTblsViaKeys.TryGetValue(nestedTable.StructuralKey, out ulong current) &&
                    current == fullValueStart &&
                    _nestedTblsViaKeys.Remove(nestedTable.StructuralKey);
                if (!keyRemoved)
                {
                    byte[] structuralKey = null;
                    foreach (KeyValuePair<byte[], ulong> byKey in _nestedTblsViaKeys)
                    {
                        if (byKey.Value == fullValueStart)
                        {
                            structuralKey = byKey.Key;
                            break;
                        }
                    }

                    if (structuralKey != null)
                        _nestedTblsViaKeys.Remove(structuralKey);
                }

                if (countNested > 0)
                    countNested--;
            }

            nestedTable.DetachFromCoordinator();
            return true;
        }

        private static void DisposeNestedTables(List<NestedTableInternal> nestedTables)
        {
            if (nestedTables == null)
                return;

            foreach (NestedTableInternal nestedTable in nestedTables)
                nestedTable.Dispose();
        }

        private static void Retire(NestedTableInternal child)
        {
            child.ParentRemoved = true;
            child.DetachFromCoordinator();
            if (child.quantityOpenReads == 0)
                child.Dispose();
        }

        private void RemoveParent(byte[] key, ulong address)
        {
            _nestedTblsViaKeys.Remove(key);
            MovedRoots moved = null;
            _movedRoots?.Remove(key, out moved);
            if (!_nestedTables.Remove(address, out var group))
                return;
            countNested--;
            _removedParents ??= new(ByteArrayEqualityComparer.Instance);
            // The caller's key can be a mutable array. Use the private copy.
            var entries = group.Values.GetEnumerator();
            if (!entries.MoveNext())
                return;
            bool remember = _removedParents.TryAdd(moved?.Key ?? entries.Current.StructuralKey, group);
            // Only published slots can be restored. An empty group still
            // separates late readers from the next draft with the same key.
            foreach (var (root, child) in group)
            {
                if (remember && !child.IsDraftAllocation)
                    child.ParentRemoved = true;
                else
                {
                    if (remember)
                        group.Remove(root);
                    Retire(child);
                }
            }
        }

        public void Remove(ref byte[] key)
        {
            Sync_NestedTables.EnterWriteLock();
            try
            {
                if (_nestedTblsViaKeys.TryGetValue(key, out ulong ptr))
                    RemoveParent(key, ptr);
            }
            finally
            {
                Sync_NestedTables.ExitWriteLock();
            }
        }

        public void RemoveAll()
        {
            Sync_NestedTables.EnterWriteLock();
            try
            {
                foreach (var (key, address) in _nestedTblsViaKeys)
                    RemoveParent(key, address);
            }
            finally
            {
                Sync_NestedTables.ExitWriteLock();
            }
        }

        private void FinishRemovedParents()
        {
            lock (lock_nestedTblAccess)
            {
                Sync_NestedTables.EnterWriteLock();
                try
                {
                    foreach (var group in _removedParents.Values)
                        foreach (var child in group.Values)
                            Retire(child);
                    _removedParents = null;
                }
                finally
                {
                    Sync_NestedTables.ExitWriteLock();
                }
            }
        }

        private static LTrieRow RestoredRow(LTrieRootNode parent, byte[] key)
        {
            var row = parent.GetKey(key, false, true);
            if (row.Exists && row.ValueStartPointer < 0)
                row.GetPartialValue(0, 1, false);
            return row;
        }

        private void RestoreBindings(LTrieRootNode parent)
        {
            _renameHistory = null;
            if (_movedRoots == null && _removedParents == null && System.Threading.Volatile.Read(ref countNested) == 0)
                return;
            lock (lock_nestedTblAccess)
            {
                RestoreMovedRoots();
                RestoreParentSlots(parent);
            }
        }

        private void RestoreParentSlots(LTrieRootNode parent)
        {
            Sync_NestedTables.EnterWriteLock();
            try
            {
                // A rollback can remove a whole new parent, or just a tail of
                // newly allocated slots. Never reload a root outside the old value.
                ushort rootSize = parent.Tree.Storage.TrieSettings.ROOT_SIZE;
                foreach (var (address, group) in _nestedTables)
                {
                    LTrieRow row = null;
                    byte[] key = null;
                    foreach (var (root, child) in group)
                    {
                        key = child.StructuralKey;
                        if (_removedParents == null || !_removedParents.ContainsKey(key))
                        {
                            // A surviving registration from a previous cycle was
                            // already committed. RestoreMovedRoots fixed its address.
                            if (!parent.Tree.IsCurrentReadVersion(child.ParentVersionAtOpen))
                                continue;
                            if (!child.AllocatedSlot)
                            {
                                // A slot opened inside an existing value can be in
                                // the gap created by allocating a higher slot.
                                row ??= RestoredRow(parent, key);
                                if (row.Exists && root == row.ValueStartPointer + child.SlotOffset &&
                                    child.SlotOffset + rootSize <= row.ValueFullLength)
                                {
                                    if (child.CheckPublishedParent)
                                        _nestedTblsViaKeys[key] = address;
                                    continue;
                                }
                            }
                        }
                        group.Remove(root);
                        Retire(child);
                    }
                    if (group.Count == 0)
                    {
                        _nestedTables.Remove(address);
                        if (key != null && _nestedTblsViaKeys.TryGetValue(key, out var ptr) && ptr == address)
                            _nestedTblsViaKeys.Remove(key);
                        countNested--;
                    }
                }
                if (_removedParents == null)
                    return;
                foreach (var (key, group) in _removedParents)
                {
                    LTrieRow row = null;
                    foreach (var child in group.Values)
                    {
                        if (child.quantityOpenReads == 0 ||
                            (child.AllocatedSlot && parent.Tree.IsCurrentReadVersion(child.ParentVersionAtOpen)))
                        {
                            Retire(child);
                            continue;
                        }
                        row ??= RestoredRow(parent, key);
                        if (!row.Exists || child.SlotOffset + rootSize > row.ValueFullLength)
                        {
                            Retire(child);
                            continue;
                        }
                        var address = row.CheckedRecordPointer.DynamicLength_To_UInt64_BigEndian();
                        if (!_nestedTables.TryGetValue(address, out var restored))
                        {
                            _nestedTables.Add(address, restored = new());
                            _nestedTblsViaKeys[key] = address;
                            countNested++;
                        }
                        child.ParentRemoved = false;
                        restored.Add(child.SetNewRootStart(address, row.ValueStartPointer, key), child);
                        // A late reader constructed its writer root while the draft
                        // occupied this address. Unmodified trees skip RollBack().
                        if (!child.IsModified && parent.Tree.IsCurrentReadVersion(child.ParentVersionAtOpen))
                            child.table.rn.ReadRootNode();
                    }
                }
                _removedParents = null;
            }
            finally
            {
                Sync_NestedTables.ExitWriteLock();
            }
        }

        private List<NestedTableInternal> DetachAll()
        {
            System.Threading.Interlocked.Exchange(ref _commitCycleCompletionPending, 0);
            List<NestedTableInternal> detachedTables = null;
            foreach (var nt in _nestedTables)
            {
                foreach (var dit in nt.Value)
                {
                    dit.Value.DetachFromCoordinator();
                    if (detachedTables == null)
                        detachedTables = new List<NestedTableInternal>();
                    detachedTables.Add(dit.Value);
                }
            }

            if (_removedParents != null)
            {
                foreach (var group in _removedParents.Values)
                    foreach (var child in group.Values)
                    {
                        child.DetachFromCoordinator();
                        (detachedTables ??= new()).Add(child);
                    }
                _removedParents = null;
            }
            _renameHistory = null;
            _movedRoots = null;
            _nestedTables.Clear();
            _nestedTblsViaKeys.Clear();
            _deferredClosedTables = null;
            countNested = 0;
            return detachedTables;
        }

        internal void Reset()
        {
            List<NestedTableInternal> detachedTables = null;
            lock (this.lock_nestedTblAccess)
            {
                Sync_NestedTables.EnterWriteLock();
                try
                {
                    detachedTables = DetachAll();
                }
                finally
                {
                    Sync_NestedTables.ExitWriteLock();
                }
            }

            DisposeNestedTables(detachedTables);
        }

        public void Dispose()
        {
            if (System.Threading.Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            List<NestedTableInternal> detachedTables = null;
            lock (this.lock_nestedTblAccess)
            {
                Sync_NestedTables.EnterWriteLock();
                try
                {
                    detachedTables = DetachAll();
                }
                finally
                {
                    Sync_NestedTables.ExitWriteLock();
                }
            }

            try
            {
                DisposeNestedTables(detachedTables);
            }
            finally
            {
                Sync_NestedTables.Dispose();
            }
        }
    }
}
