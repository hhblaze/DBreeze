/*
  Copyright https://github.com/wlou/HNSW.Net MIT License
  Copyright (C) 2012 dbreeze.tiesky.com / Oleksiy Solovyov / Ivars Sudmalis.
  It's a free software for those who think that it should be free.
*/

#if NET6FUNC || NET472

namespace DBreeze.HNSW
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <content>
    /// The part with the implementaion of a node in the hnsw graph.
    /// </content>
    internal partial class SmallWorld<TItem, TDistance>
    {
        /// <summary>
        /// The abstract node implementation.
        /// The <see cref="SelectBestForConnecting(IList{Node})"/> must be implemented by the subclass.
        /// </summary>
        internal abstract class Node : IComparer<Node>
        {
            /// <summary>
            /// Initializes a new instance of the <see cref="Node"/> class.
            /// </summary>
            /// <param name="id">The identifier of the node.</param>
            /// <param name="item">The item which is represented by the node.</param>
            /// <param name="maxLevel">The maximum level until which the node exists.</param>
            /// <param name="distance">The distance function for attached items.</param>
            /// <param name="parameters">The parameters of the algorithm.</param>
            public Node(int id, long externalId, TItem item, int maxLevel, SmallWorld<TItem, TDistance>.Graph graph, bool fromDB=false)
            {
                this.Id = id;
                this.ExternalId = externalId;               
                this.MaxLevel = maxLevel;                

                this.Graph = graph;

                if(!fromDB)
                {
#if DBREEZE_VECTOR_CYCLES
                    // Search uses a virtual internal node. All long external IDs are valid.
                    if (id == -1)
#else
                    if (externalId == uint.MaxValue) //needed for the search (virtual node is being created)
#endif
                        TempItem = item;
                    else
                    {
                        //only real nodes in the cache
                        graph.NodeCache.AddNode(this);
                                                
                        this.Changed = true;
                    }


                    this.Connections = new List<List<int>>(this.MaxLevel + 1);
                    for (int level = 0; level <= this.MaxLevel; ++level)
                    {
                        this.Connections.Add(new List<int>(GetM(this.Graph.Parameters.M, level)));
                    }
                    
                    // Initialize protected connections dictionary
                    this.ProtectedConnections = new Dictionary<int, HashSet<int>>();
                }
                else
                {
                    // Initialize protected connections for nodes loaded from DB
                    if (this.ProtectedConnections == null)
                        this.ProtectedConnections = new Dictionary<int, HashSet<int>>();
                }

            }

            /// <summary>
            /// Gets or sets whether this node is marked as deleted (soft delete).
            /// </summary>
            public bool Deleted { get; set; } = false;

            private static readonly Comparer<TDistance> DistanceComparer = Comparer<TDistance>.Default;

            public TDistance From(Node departure)
            {              

                TDistance result;              

                if (!this.Graph.DistanceCache.TryGetValue(this.Id, departure.Id, out result))
                {
                    
#if DBREEZE_VECTOR_CYCLES
                    result = Measure(departure, departure.Item, Item);
#else
                    result = this.Graph._composer._distance(departure.Item, this.Item); //Access via graph
#endif

                    this.Graph.DistanceCache.Add(this.Id, departure.Id, result);
                }

                return result;
            }
#if DBREEZE_VECTOR_CYCLES
            internal TDistance Measure(Node departure, TItem from, TItem to)
            {
                if (!(from is Array left) || left.Length == 0)
                    throw new System.IO.InvalidDataException($"Missing HNSW coordinates for ID {departure.ExternalId}.");
                if (!(to is Array right) || right.Length == 0)
                    throw new System.IO.InvalidDataException($"Missing HNSW coordinates for ID {ExternalId}.");
                if (left.Length != right.Length)
                {
                    if (Id == -1)
                        throw new ArgumentException("Query dimension differs from the index.", "queryVector");
                    throw new System.IO.InvalidDataException("Inconsistent HNSW vector dimensions.");
                }
                return Graph._composer._distance(from, to);
            }
#endif
            public int Compare(Node x, Node y)
            {
                var fromX = this.From(x);
                var fromY = this.From(y);
                return DistanceComparer.Compare(fromX, fromY);
            }

            public SmallWorld<TItem, TDistance>.Graph Graph = null;

            /// <summary>
            /// Gets the identifier of the node.
            /// </summary>
            public int Id { get; private set; }

            /// <summary>
            /// Gets the external identifier of the item.
            /// </summary>
            public long ExternalId { get; private set; }

            /// <summary>
            /// Gets the maximum level of the node.
            /// </summary>
            public int MaxLevel { get; private set; }

            /// <summary>
            /// Needed for the knn-search, for the query the Node is also created
            /// </summary>
            public TItem TempItem { get; private set; }

            /// <summary>
            /// Gets the item associated with the node.
            /// </summary>
            public TItem Item 
            { 
                get { 
                    if(TempItem == null)
                    {  
                        return this.Graph.GetItem(this.ExternalId);
                       
                    }                        
                    else
                        return TempItem;
                }
                
            }

            public bool Changed = false;

            /// <summary>
            /// Gets all connections of the node on all layers.
            /// </summary>            
            public List<List<int>> Connections { get; set; }

            /// <summary>
            /// Protected connections that must not be removed by SelectBestForConnecting.
            /// Used to maintain graph connectivity when entryPoint changes.
            /// Key: level, Value: set of protected node IDs
            /// </summary>
            public Dictionary<int, HashSet<int>> ProtectedConnections { get; set; }

            private static readonly List<Node> EmptyNodeList = new List<Node>();
            

            public List<Node> GetConnections(int level)
            {
                if (level < this.Connections.Count)
                {

                    return this.Connections[level].Select(r => this.Graph.NodeCache.GetNode(r)).ToList();
                    //return this.Connections[level];
                }

                return EmptyNodeList;
            }
          

            /// <summary>
            /// Add connections to the node on the specific layer.
            /// </summary>
            /// <param name="newNeighbour">The node to connect with.</param>
            /// <param name="level">The level of the layer.</param>           
            public void AddConnection(Node newNeighbour, int level)
            {
                var levelConnections = this.Connections[level];
                if ((levelConnections.Count + 1) > GetM(this.Graph.Parameters.M, level))
                {
#if DBREEZE_VECTOR_CYCLES
                    // The heap consumes its input. Keep the original IDs until pruning is complete.
                    if (Graph.Walk is { } walk && !ProtectedConnections.ContainsKey(level))
                    {
                        walk.Prune(this, levelConnections, newNeighbour, GetM(Graph.Parameters.M, MaxLevel));
                        Changed = true;
                        return;
                    }
                    var candidates = new List<Node>(levelConnections.Count + 1);
                    foreach (int id in levelConnections)
                        candidates.Add(Graph.NodeCache.GetNode(id));
                    candidates.Add(newNeighbour);

                    var selected = SelectBestForConnecting(candidates);
                    if (ProtectedConnections.TryGetValue(level, out var required))
                    {
                        // Only preserve existing edges. Do not revive dangling IDs in legacy data.
                        var kept = new List<int>(selected.Count + required.Count);
                        foreach (var node in selected)
                            kept.Add(node.Id);
                        foreach (int id in required)
                            if (!kept.Contains(id) && levelConnections.Contains(id))
                                kept.Add(id);
                        Connections[level] = kept;
                    }
                    else
                    {
                        levelConnections.Clear();
                        foreach (var node in selected)
                            levelConnections.Add(node.Id);
                    }
#else
                    var levelNeighbours = levelConnections.Select(r => this.Graph.NodeCache.GetNode(r)).ToList();
                    levelNeighbours.Add(newNeighbour);
                    
                    // Select best connections while preserving protected ones
                    var selected = this.SelectBestForConnecting(levelNeighbours);
                    
                    // Ensure all protected connections are included - OPTIMIZED with HashSet
                    if (this.ProtectedConnections.TryGetValue(level, out var protectedSet) && protectedSet.Count > 0)
                    {
                        // Create HashSet for O(1) lookup instead of O(M) with Any()
                        var selectedIds = new HashSet<int>(selected.Select(n => n.Id));
                        
                        // Single pass through levelNeighbours - O(N) instead of O(P×N)
                        foreach (var neighbour in levelNeighbours)
                        {
                            if (protectedSet.Contains(neighbour.Id) && !selectedIds.Contains(neighbour.Id))
                            {
                                selected.Add(neighbour);
                            }
                        }
                    }
                    
                    this.Connections[level] = selected.Select(r => r.Id).ToList();
#endif
                }
                else
                {
                    this.Connections[level].Add(newNeighbour.Id);
                }

                this.Changed = true;
            }
            
            /// <summary>
            /// Mark a connection as protected (must not be removed by SelectBestForConnecting).
            /// Used to maintain graph connectivity.
            /// </summary>
            /// <param name="nodeId">The ID of the node to protect</param>
            /// <param name="level">The level at which to protect the connection</param>
            public void ProtectConnection(int nodeId, int level)
            {
                if (!this.ProtectedConnections.ContainsKey(level))
                {
                    this.ProtectedConnections[level] = new HashSet<int>();
                }
                this.ProtectedConnections[level].Add(nodeId);
#if DBREEZE_VECTOR_CYCLES
                if (!Connections[level].Contains(nodeId))
                    Connections[level].Add(nodeId);
#endif
                this.Changed = true;
            }
           

            /// <summary>
            /// The algorithm which selects best neighbours from the candidates for this node.
            /// </summary>
            /// <param name="candidates">The candidates for connecting.</param>
            /// <returns>Best nodes selected from the candidates.</returns>
            public abstract List<Node> SelectBestForConnecting(List<Node> candidates);

            /// <summary>
            /// Get maximum allowed connections for the given layer.
            /// </summary>
            /// <remarks>
            /// Article: Section 4.1:
            /// "Selection of the Mmax0 (the maximum number of connections that an element can have in the zero layer) also
            /// has a strong influence on the search performance, especially in case of high quality(high recall) search.
            /// Simulations show that setting Mmax0 to M(this corresponds to kNN graphs on each layer if the neighbors
            /// selection heuristic is not used) leads to a very strong performance penalty at high recall.
            /// Simulations also suggest that 2∙M is a good choice for Mmax0;
            /// setting the parameter higher leads to performance degradation and excessive memory usage".
            /// </remarks>
            /// <param name="baseM">Base M parameter of the algorithm.</param>
            /// <param name="level">The level of the layer.</param>
            /// <returns>The maximum number of connections.</returns>
            protected static int GetM(int baseM, int level)
            {
                return level == 0 ? 2 * baseM : baseM;
            }
        }

        /// <summary>
        /// The implementation of the SELECT-NEIGHBORS-SIMPLE(q, C, M) algorithm.
        /// Article: Section 4. Algorithm 3.
        /// </summary>
        private class NodeAlg3 : Node
        {
            /// <summary>
            /// Initializes a new instance of the <see cref="NodeAlg3"/> class.
            /// </summary>
            /// <param name="id">The identifier of the node.</param>
            /// <param name="item">The item which is represented by the node.</param>
            /// <param name="maxLevel">The maximum level until which the node exists.</param>
            /// <param name="distance">The distance function for attached items.</param>
            /// <param name="parameters">The parameters of the algorithm.</param>
            public NodeAlg3(int id, long externalId, TItem item, int maxLevel, SmallWorld<TItem, TDistance>.Graph graph, bool fromDB = false)
                : base(id, externalId, item, maxLevel, graph, fromDB)
            {
            }

            /// <inheritdoc />
            public override List<Node> SelectBestForConnecting(List<Node> candidates)
            {
                /*
                 * q ← this
                 * return M nearest elements from C to q
                 */

#if DBREEZE_VECTOR_CYCLES
                if (Graph.Walk is { } walk)
                    return walk.Select(this, candidates, GetM(Graph.Parameters.M, MaxLevel));
#endif
                IComparer<Node> fartherIsLess = this.Reverse();
                var candidatesHeap = new BinaryHeap<Node>(candidates, fartherIsLess);

                var result = new List<Node>(GetM(this.Graph.Parameters.M, this.MaxLevel) + 1);
                while (candidatesHeap.Count > 0 && result.Count < GetM(this.Graph.Parameters.M, this.MaxLevel))
                {
                    result.Add(candidatesHeap.Pop());
                }

                return result;
            }
        }

        /// <summary>
        /// The implementation of the SELECT-NEIGHBORS-HEURISTIC(q, C, M, lc, extendCandidates, keepPrunedConnections) algorithm.
        /// Article: Section 4. Algorithm 4.
        /// </summary>
        private class NodeAlg4 : Node
        {
            /// <summary>
            /// Initializes a new instance of the <see cref="NodeAlg4"/> class.
            /// </summary>
            /// <param name="id">The identifier of the node.</param>
            /// <param name="item">The item which is represented by the node.</param>
            /// <param name="maxLevel">The maximum level until which the node exists.</param>
            /// <param name="distance">The distance function for attached items.</param>
            /// <param name="parameters">The parameters of the algorithm.</param>
            public NodeAlg4(int id, long externalId, TItem item, int maxLevel, SmallWorld<TItem, TDistance>.Graph graph, bool fromDB = false)
                : base(id, externalId, item, maxLevel, graph, fromDB)
            {
            }

            /// <inheritdoc />
            public override List<Node> SelectBestForConnecting(List<Node> candidates)
            {
                /*
                * q ← this
                * R ← ∅    // result
                * W ← C    // working queue for the candidates
                * if expandCandidates  // expand candidates
                *   for each e ∈ C
                *     for each eadj ∈ neighbourhood(e) at layer lc
                *       if eadj ∉ W
                *         W ← W ⋃ eadj
                *
                * Wd ← ∅ // queue for the discarded candidates
                * while │W│ gt 0 and │R│ lt M
                *   e ← extract nearest element from W to q
                *   if e is closer to q compared to any element from R
                *     R ← R ⋃ e
                *   else
                *     Wd ← Wd ⋃ e
                *
                * if keepPrunedConnections // add some of the discarded connections from Wd
                *   while │Wd│ gt 0 and │R│ lt M
                *   R ← R ⋃ extract nearest element from Wd to q
                *
                * return R
                */

#if DBREEZE_VECTOR_CYCLES
                int limit = GetM(Graph.Parameters.M, MaxLevel);
                var nearest = new BinaryHeap<Node>(candidates, this.Reverse());
                var result = new List<Node>(limit);
                bool keep = Graph.Parameters.KeepPrunedConnections;
                if (keep && nearest.Count <= limit)
                {
                    while (nearest.Count > 0)
                        result.Add(nearest.Pop());
                    return result;
                }

                // Compare the candidate with its selected peers. Distances from this
                // node alone are already ordered by the heap and cannot test diversity.
                var discarded = keep ? new List<Node>(limit) : null;
                while (nearest.Count > 0 && result.Count < limit)
                {
                    var candidate = nearest.Pop();
                    var distance = From(candidate);
                    bool accept = true;
                    foreach (var peer in result)
                    {
                        if (DLt(candidate.From(peer), distance))
                        {
                            accept = false;
                            break;
                        }
                    }
                    if (accept)
                        result.Add(candidate);
                    else if (keep && discarded.Count < limit - result.Count)
                        discarded.Add(candidate);
                }

                // The discarded prefix is already in increasing distance order.
                if (keep)
                    for (int i = 0; i < discarded.Count && result.Count < limit; i++)
                        result.Add(discarded[i]);
                return result;
#else
                IComparer<Node> closerIsLess = this;
                IComparer<Node> fartherIsLess = closerIsLess.Reverse();

                var resultHeap = new BinaryHeap<Node>(new List<Node>(GetM(this.Graph.Parameters.M, this.MaxLevel) + 1), closerIsLess);
                var candidatesHeap = new BinaryHeap<Node>(candidates, fartherIsLess);

                // expand candidates option is enabled
                if (this.Graph.Parameters.ExpandBestSelection)
                {
                    var candidatesIds = new HashSet<int>(candidates.Select(c => c.Id));
                    foreach (var neighbour in this.GetConnections(this.MaxLevel))
                    {
                        if (!candidatesIds.Contains(neighbour.Id))
                        {
                            candidatesHeap.Push(neighbour);
                            candidatesIds.Add(neighbour.Id);
                        }
                    }
                }

                // main stage of moving candidates to result
                var discardedHeap = new BinaryHeap<Node>(new List<Node>(candidatesHeap.Count), fartherIsLess);
                while (candidatesHeap.Count > 0 && resultHeap.Count < GetM(this.Graph.Parameters.M, this.MaxLevel))
                {
                    var candidate = candidatesHeap.Pop();
                    var farestResult = resultHeap.Count == 0 ? null : resultHeap.Peek();

                    if (farestResult == null
                    || DLt(this.From(candidate), this.From(farestResult)))
                    {
                        resultHeap.Push(candidate);
                    }
                    else if (this.Graph.Parameters.KeepPrunedConnections)
                    {
                        discardedHeap.Push(candidate);
                    }
                }

                // keep pruned option is enabled
                if (this.Graph.Parameters.KeepPrunedConnections)
                {
                    while (discardedHeap.Count > 0 && resultHeap.Count < GetM(this.Graph.Parameters.M, this.MaxLevel))
                    {
                        resultHeap.Push(discardedHeap.Pop());
                    }
                }

                return resultHeap.Buffer;
#endif
            }
        }
    }
}
#endif
