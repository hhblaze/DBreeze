using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace DBreeze.HNSW
{
    internal partial class SmallWorld<TItem, TDistance>
    {
        // Insertion and committed search use separate workspaces. Keep the
        // existing heap layout and tie breaking, including heapifying an
        // unsorted list when pruning reverse edges.
        internal sealed class GraphWalk
        {
            private struct Slot
            {
                internal Node Node;
                internal TItem Item;
                internal int Visit;
                internal TDistance[] Ordered;
            }

            private readonly Graph _graph;
            private Slot[] _slots;
            private int _visit;
            private readonly Heap _nearest = new(true);
            private readonly Heap _farthest = new(false);

            private readonly long _version;
            private long _remaining;

            internal GraphWalk(Graph graph, long version = 0, int capacity = 0)
            {
                _graph = graph;
                _version = version;
                if (capacity > 0) _slots = new Slot[capacity];
                _remaining = 16 * 1024 * 1024 - graph.Count * 40L;
            }

            internal bool Matches(Graph graph, long version) =>
                _graph == graph && _version == version && _remaining > 0;

            internal bool TryQuery(Node target, int k, PriorityQueue<KNNSearchResult, TDistance> results)
            {
                try
                {
                    var best = _graph.entryPoint;
                    for (int level = best.MaxLevel; level > 0; --level)
                    {
                        if (!Traverse(best, target, 1, level)) return false;
                        best = _slots[_farthest.Items[0].Id].Node;
                    }
                    if (!Traverse(best, target, Math.Min(k, _graph.Count), 0)) return false;
                    for (int i = 0; i < _farthest.Count; i++)
                    {
                        var hit = _farthest.Items[i];
                        results.Enqueue(new KNNSearchResult
                        {
                            Id = hit.Id,
                            ExternalId = _slots[hit.Id].Node.ExternalId,
                            Distance = hit.Distance
                        }, hit.Distance);
                    }
                    return true;
                }
                finally
                {
                    // The budget controls retention between queries. The active
                    // search may itself need more data than fits in the cache.
                    if (_remaining <= 0)
                    {
                        _slots = null;
                        _nearest.Items = _farthest.Items = Array.Empty<Score>();
                    }
                }
            }

            internal void PrepareReader() => _slots ??= new Slot[_graph.Count];

            private Node Get(int id)
            {
                if ((uint)id >= (uint)_slots.Length)
                    return _graph.NodeCache.GetNode(id);
                return _slots[id].Node ??= _graph.NodeCache.GetNode(id);
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private TItem Coordinates(Node node)
            {
                if ((uint)node.Id >= (uint)_slots.Length) return node.Item;
                ref var slot = ref _slots[node.Id];
                if (slot.Item == null) Load(node, ref slot);
                return slot.Item;
            }

            private void Load(Node node, ref Slot slot)
            {
                slot.Item = node.Item;
                if (_version == 0 || slot.Item is not Array coordinates) return;

                // Budget for the decoded node, arrays, list capacity and the
                // optional sets of protected connections.
                _remaining -= 512L + Buffer.ByteLength(coordinates);
                foreach (var list in node.Connections)
                    if (list != null) _remaining -= 48L + list.Capacity * 4L;
                foreach (var set in node.ProtectedConnections.Values)
                    if (set != null) _remaining -= 256L + set.Count * 64L;
            }

            internal List<Node> Search(Node start, Node target, int k, int level)
            {
                if (!Traverse(start, target, k, level)) return null;
                var result = new List<Node>(_farthest.Count);
                for (int i = 0; i < _farthest.Count; i++) result.Add(_slots[_farthest.Items[i].Id].Node);
                return result;
            }

            private bool Traverse(Node start, Node target, int k, int level)
            {
                if (_visit == int.MaxValue)
                {
                    for (int i = 0; i < _slots.Length; i++) _slots[i].Visit = 0;
                    _visit = 0;
                }
                if ((uint)start.Id >= (uint)_slots.Length) return false;
                int visit = ++_visit;
                var point = Coordinates(target);
                var first = new Score(start.Id, target.Measure(start, Coordinates(start), point));
                _nearest.Reset();
                _farthest.Reset();
                _nearest.Push(first);
                _farthest.Push(first);
                _slots[start.Id].Node = start;
                _slots[start.Id].Visit = visit;
                while (_nearest.Count > 0)
                {
                    var top = _nearest.Pop();
                    if (DGt(top.Distance, _farthest.Items[0].Distance)) break;
                    var current = _slots[top.Id].Node;
                    if (level >= current.Connections.Count) continue;
                    foreach (int id in current.Connections[level])
                    {
                        // A reader may see a bucket extended by another writer.
                        // Let the ordinary path resolve and validate such links.
                        if ((uint)id >= (uint)_slots.Length) return false;
                        ref var slot = ref _slots[id];
                        if (slot.Visit == visit) continue;
                        slot.Visit = visit;
                        var next = slot.Node ??= _graph.NodeCache.GetNode(id);
                        if (slot.Item == null) Load(next, ref slot);
                        var distance = target.Measure(next, slot.Item, point);
                        if (_farthest.Count == k && !DLt(distance, _farthest.Items[0].Distance))
                            continue;
                        var scored = new Score(next.Id, distance);
                        _nearest.Push(scored);
                        _farthest.Push(scored);
                        if (_farthest.Count > k) _farthest.Pop();
                    }
                }
                return true;
            }

            internal List<Node> Select(Node target, List<Node> candidates, int limit)
            {
                _nearest.Reset(candidates.Count);
                var point = Coordinates(target);
                foreach (var node in candidates)
                    _nearest.Append(new Score(node.Id, target.Measure(node, Coordinates(node), point)));
                _nearest.Heapify();
                var result = new List<Node>(Math.Min(limit, candidates.Count));
                while (_nearest.Count != 0 && result.Count < limit) result.Add(Get(_nearest.Pop().Id));
                return result;
            }

            internal void Prune(Node target, List<int> edges, Node added, int limit)
            {
                var point = Coordinates(target);
                var distance = target.Measure(added, Coordinates(added), point);
                // After a complete prune on a base-only node the list is sorted.
                // Strict distances have a unique order. For ties use the same
                // heap as the first prune, including its non-stable tie order.
                ref var slot = ref _slots[target.Id];
                var order = slot.Ordered;
                if (order != null && edges.Count == limit)
                {
                    int i = limit;
                    while (i > 0 && DLt(distance, order[i - 1])) i--;
                    if (i == 0 || DLt(order[i - 1], distance))
                    {
                        if (i < limit)
                        {
                            Array.Copy(order, i, order, i + 1, limit - i - 1);
                            order[i] = distance;
                            edges.RemoveAt(limit - 1);
                            edges.Insert(i, added.Id);
                        }
                        return;
                    }
                }
                _nearest.Reset(edges.Count + 1);
                foreach (int id in edges)
                {
                    var node = Get(id);
                    _nearest.Append(new Score(node.Id, target.Measure(node, Coordinates(node), point)));
                }
                _nearest.Append(new Score(added.Id, distance));
                _nearest.Heapify();
                if (target.MaxLevel == 0) order ??= new TDistance[limit];
                edges.Clear();
                while (_nearest.Count != 0 && edges.Count < limit)
                {
                    var score = _nearest.Pop();
                    int index = edges.Count;
                    edges.Add(score.Id);
                    if (order == null) continue;
                    if (index > 0 && !DLt(order[index - 1], score.Distance)) order = null;
                    else order[index] = score.Distance;
                }
                slot.Ordered = order;
            }

            // A heap move copies a dense bucket ID and a scalar, not a managed reference.
            private readonly record struct Score(int Id, TDistance Distance);

            private sealed class Heap
            {
                private readonly bool _min;
                internal Score[] Items = Array.Empty<Score>();
                internal int Count;

                internal Heap(bool min) => _min = min;
                internal void Reset(int capacity = 0)
                {
                    Count = 0;
                    if (Items.Length < capacity) Items = new Score[capacity];
                }

                internal void Append(Score value) => Items[Count++] = value;
                internal void Heapify()
                {
                    for (int i = (Count >> 1) - 1; i >= 0; --i) Down(i, Items[i]);
                }

                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                private bool Before(Score a, Score b)
                {
                    // Both supported distance functions reject non-finite results.
                    if (typeof(TDistance) == typeof(float))
                    {
                        float x = (float)(object)a.Distance, y = (float)(object)b.Distance;
                        return _min ? x < y : x > y;
                    }
                    if (typeof(TDistance) == typeof(double))
                    {
                        double x = (double)(object)a.Distance, y = (double)(object)b.Distance;
                        return _min ? x < y : x > y;
                    }
                    return _min ? DLt(a.Distance, b.Distance) : DGt(a.Distance, b.Distance);
                }

                internal void Push(Score value)
                {
                    if (Count == Items.Length) Array.Resize(ref Items, Math.Max(8, Count * 2));
                    int i = Count++;
                    while (i > 0)
                    {
                        int parent = (i - 1) >> 1;
                        if (!Before(value, Items[parent])) break;
                        Items[i] = Items[parent];
                        i = parent;
                    }
                    Items[i] = value;
                }

                internal Score Pop()
                {
                    var top = Items[0];
                    if (--Count > 0) Down(0, Items[Count]);
                    return top;
                }

                private void Down(int i, Score value)
                {
                    int firstLeaf = Count >> 1;
                    while (i < firstLeaf)
                    {
                        int child = (i << 1) + 1;
                        int right = child + 1;
                        if (right < Count && Before(Items[right], Items[child])) child = right;
                        if (!Before(Items[child], value)) break;
                        Items[i] = Items[child];
                        i = child;
                    }
                    Items[i] = value;
                }
            }
        }
    }
}
