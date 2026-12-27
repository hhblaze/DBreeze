/*
  Copyright (C) 2012 dbreeze.tiesky.com / Alex Solovyov / Ivars Sudmalis.
  It's free software for those who think that it should be free.
*/

using System;
using DBreeze.Utils;

namespace DBreeze.DataTypes
{
    public partial class NestedTable
    {
        partial void CloseTemporaryHandle() => CloseTable();

        // Only WABI's internal ID table uses this shortcut. A regular Max
        // saves the writer's pending nodes and walks back down from the root.
        internal int MaxDocumentId()
        {
            if (_tableExists && _insertAllowed)
            {
                EnsureReadLifetime();
                if (_tbl._masterTrie.NestedTablesCoordinator.ModificationThreadId == Environment.CurrentManagedThreadId)
                {
                    _tbl.table.CheckTableCanBeModified();
                    if (_tbl.table.rn.TryGetRightmostInt32Key(out var bytes))
                        return DataTypesConvertor.ConvertBackKey<int>(bytes);
                }
            }

            return Max<int, byte[]>().Key;
        }

        internal DBreeze.LianaTrie.LTrie CommittedOwner => _tbl != null &&
            _tbl._masterTrie.NestedTablesCoordinator.ModificationThreadId == -1
                ? _tbl._masterTrie : null;

    }

    internal partial class NestedTableInternal
    {
        // Each open descendant keeps the chain to the master registered.
        // Never nest coordinator locks. Commit visits them in the other direction.
        internal void RetainAncestorHandles()
        {
            for (var p = _parentNestedTable; p != null; p = p._parentNestedTable)
            {
                lock (p.ParentTrie.NestedTablesCoordinator.lock_nestedTblAccess)
                {
                    if (p.CoordinatorOwned)
                        p.quantityOpenReads++;
                }
            }
        }

        partial void ReleaseAncestorHandles()
        {
            for (var p = _parentNestedTable; p != null; p = p._parentNestedTable)
                if (p.CoordinatorOwned)
                    p.ParentTrie.NestedTablesCoordinator.CloseTable(p);
        }

        internal bool ParentRemoved;
        internal bool AllocatedSlot;
        internal long ParentVersionAtOpen;
        internal bool IsDraftAllocation => AllocatedSlot && ParentTrie.IsCurrentReadVersion(ParentVersionAtOpen);
        internal long SlotOffset => _shiftFromValueStart;

        internal void BindSlot(long version, bool allocated)
        {
            _storage.Owner = this;
            ParentVersionAtOpen = version;
            AllocatedSlot = allocated;
        }

        // A first reader may arrive after an unobserved deletion. In that case
        // no child existed for RemoveParent to detach. Resolve the committed
        // identity on its first subsequent read, never from a writer's draft.
        internal bool ParentHasPendingChanges => ParentTrie.TableIsModified;
        internal volatile bool CheckPublishedParent;

        private bool LostParent()
        {
            var parent = ParentTrie;
            if (parent.IsCurrentReadVersion(ParentVersionAtOpen))
                return false;
            var row = parent.GetKey(StructuralKey, true, true);
            if (!row.Exists || row.CheckedRecordPointer.DynamicLength_To_UInt64_BigEndian() != FullValueStart)
                return true;
            if (row.ValueStartPointer < 0)
                row.GetPartialValue(0, 1, true);
            if (SlotOffset + parent.Storage.TrieSettings.ROOT_SIZE > row.ValueFullLength)
                return true;
            CheckPublishedParent = false;
            return false;
        }

        // All descendants lose their write target when any ancestor disappears.
        // An ordinary write needs no key lookup, lock or allocation.
        partial void EnsureSlotAvailable(bool write)
        {
            for (var current = this; current != null; current = current._parentNestedTable)
                if (current.ParentRemoved ? write || !current.CoordinatorOwned :
                    !write && current.CheckPublishedParent && current.LostParent())
                    throw new InvalidOperationException("The nested table no longer belongs to the parent row. Reopen it with InsertTable.");
        }
    }
}
