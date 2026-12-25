using System;
using System.Collections.Generic;
using DBreeze.Storage;
using DBreeze.Transactions;

namespace DBreeze.LianaTrie
{
    public partial class LTrieRootNode
    {
        private DetachedBranches _branches;
        private int _turns;

        // Small disk commits retain their original write pattern. Suppressing
        // the node write on a fresh table can increase durable flush latency.
        internal bool CanSkipStableLink =>
            _branches != null || Tree.Storage is StorageLayer { IsMemory: true };

        // A short batch of up to ten writes must not allocate a branch index.
        private const int CacheAfterTurns = 11;

        // Only a writer can detach nodes. Increasing and decreasing scans keep the
        // original single-path algorithm, including its allocation-free path changes.
        private void LeaveWriterPath(int depth, byte label)
        {
            if (_branches == null)
            {
                int sign = label > _generationMap[depth].Value ? 1 : -1;
                if ((_turns ^ sign) < 0 || _turns == 0)
                    _turns = sign * Math.Min(CacheAfterTurns, Math.Abs(_turns) + 1);

                if (Math.Abs(_turns) >= CacheAfterTurns && Tree.IndexTreeIsModified && Tree.rn == this &&
                    DefaultPointerLen == 5 && Tree.OverWriteIsAllowed)
                {
                    LTrie master = Tree;
                    while (master?.Storage is NestedTableStorage nested)
                        master = nested.Owner?._masterTrie;

                    if (master?.BranchWriter is { } owner &&
                        master.Storage is StorageLayer { IsLocal: true } layer &&
                        !layer.DbreezeConfiguration.Backup.IsActive &&
                        DetachedBranches.CanStart(owner))
                        _branches = new DetachedBranches(owner, this);
                }
            }

            if (_branches == null)
                Save_GM_nodes_Starting_From(depth);
            else
            {
                // A detached parent always follows all its children in the queue.
                // Reentering any child first takes its ancestors out of the queue.
                for (int j = _generationMap.Count() - 1; j >= depth; --j)
                    _branches.Put(_generationMap[j - 1], _generationMap[j]);
            }
            _generationMap.RemoveBiggerOrEqualThenKey(depth);
        }

        internal void DiscardBranches()
        {
            _turns = 0;
            _branches?.Release();
            _branches = null;
        }

        private void DrainBranches()
        {
            if (_branches == null) return;
            _branches.Flush();
            DiscardBranches();
        }

        // Entries are keyed by logical edge, never by an address which can be
        // missing for a new node or change as its reservation grows. The owner
        // accounts for all tables and nested trees. Eviction stays within the
        // current tree so writing A cannot fail half way through flushing B.
        private sealed class DetachedBranches
        {
            // Charge all trees to one transaction. With five-byte pointers a node
            // and its children use 2,016 bytes, plus a pointer array. New nodes
            // have no before-image. Keep the index capacity charged on reuse.
            private const int Budget = 16 * 1024 * 1024;
            private const int QueueBytes = 1024;
            // Entry plus dictionary slot and bucket, including spare capacity.
            private const int EntryBytes = 288;
            private const int NodeBytes = 2048;

            internal static bool CanStart(TransactionUnit owner) =>
                owner.DetachedBytes <= Budget - QueueBytes - EntryBytes - NodeBytes - 2048;

            private readonly TransactionUnit _owner;
            private readonly Dictionary<(LTrieGenerationNode Parent, byte Label), Entry> _index = new();
            private Entry _first, _last, _free;
            private int _bytes;
            private readonly LTrieRootNode _root;
            private int _evictions;
            internal LeafWrites Pending { get; private set; }

            private sealed class Entry
            {
                internal LTrieGenerationNode Parent, Node;
                internal Entry Older, Newer;
                internal int ResidentBytes;
            }

            internal DetachedBranches(TransactionUnit owner, LTrieRootNode root)
            {
                _owner = owner;
                _root = root;
                Charge(QueueBytes);
            }

            private void Charge(int bytes)
            {
                _bytes += bytes;
                _owner.DetachedBytes += bytes;
            }

            internal void Put(LTrieGenerationNode parent, LTrieGenerationNode node)
            {
                // Include array overhead and round the retained image up to 64 bytes.
                int resident = NodeBytes;
                if (node.KidsBeforeModification is byte[] image)
                    resident += (image.Length + 24 + 63) & ~63;

                int page = Pending?.NeedsPage == true ? LeafWrites.PageBytes : 0;
                while (_owner.DetachedBytes + resident + page + (_free == null ? EntryBytes : 0) > Budget)
                {
                    if (_first == null)
                    {
                        // Another tree used the space while this path was active.
                        // No detached child remains, so the node can be saved directly.
                        Pending?.BeforeSave(node);
                        Save(parent, node);
                        return;
                    }
                    SaveOldest();
                    // Only a sustained random load into a new local disk table
                    // should trade full nodes for compact pages. Grow one page at
                    // a time, charging its arrays and share of the index on reuse.
                    if (++_evictions == 4096 && _bytes > 14 * 1024 * 1024 &&
                        _root.Tree.Storage is StorageLayer { IsLocalDisk: true } &&
                        _root.Tree.Storage.Length == _root.DefaultRootSize)
                        Pending = new LeafWrites();
                }

                if (page != 0)
                {
                    Charge(page);
                    Pending.Grow();
                }

                Entry entry = _free;
                if (entry == null)
                {
                    entry = new Entry();
                    Charge(EntryBytes);
                }
                else
                    _free = entry.Newer;

                Charge(resident);
                entry.ResidentBytes = resident;
                _index.Add((parent, node.Value), entry);
                entry.Parent = parent;
                entry.Node = node;
                entry.Older = _last;
                entry.Newer = null;
                if (_last == null) _first = entry;
                else _last.Newer = entry;
                _last = entry;
            }

            internal LTrieGenerationNode Take(LTrieGenerationNode parent, byte label)
            {
                if (!_index.Remove((parent, label), out Entry entry)) return null;
                if (entry.Older == null) _first = entry.Newer;
                else entry.Older.Newer = entry.Newer;
                if (entry.Newer == null) _last = entry.Older;
                else entry.Newer.Older = entry.Older;

                // WriteSelf can replace the before-image. Refund the admission
                // charge, leaving the reusable entry and dictionary space charged.
                Charge(-entry.ResidentBytes);
                var node = entry.Node;
                entry.Node = entry.Parent = null;
                entry.Older = null;
                entry.Newer = _free;
                _free = entry;
                return node;
            }

            private void SaveOldest()
            {
                var parent = _first.Parent;
                var node = _first.Node;
                Pending?.BeforeSave(node);
                Save(parent, node);
                Take(parent, node.Value);
                Pending?.Remember(parent, node);
            }

            internal static void Save(LTrieGenerationNode parent, LTrieGenerationNode node)
            {
                node.WriteSelf();
                if (node.ToChangeParentNode)
                {
                    if (node.ToRemoveFromParentNode) parent.RemoveKidPointer(node.Value);
                    else parent.SetupKidPointer(node.Value, node.Pointer);
                    node.ToChangeParentNode = node.ToRemoveFromParentNode = false;
                }
            }

            internal void Flush()
            {
                Pending?.Flush();
                Pending = null;
                while (_first != null) SaveOldest();
            }

            internal void Release() => _owner.DetachedBytes -= _bytes;
        }
    }
}

