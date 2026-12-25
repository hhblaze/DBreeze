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
    using System.IO;
    using System.Linq;
    using System.Runtime.Serialization.Formatters.Binary; //TODO: remove serializers
    using System.Text;  

    /// <content>
    /// The part with the implemenation of a hierarchical small world graph.
    /// </content>
    internal partial class SmallWorld<TItem, TDistance>
    {
        /// <summary>
        /// The layered graph implementation.
        /// </summary>
        internal class Graph
        {
            public Node entryPoint;
#if DBREEZE_VECTOR_CYCLES
            internal GraphWalk Walk;
#endif

            public DistanceCache<TDistance> DistanceCache;
            public NodeCache NodeCache;

            /// <summary>
            /// Gets parameters of the algorithm.
            /// </summary>
            public Parameters Parameters { get; private set; }

            public Bucket _bucket;

            public Composer _composer;


            public Graph(Composer composer, Bucket bucket, int entryPointId=-1)
                :this(composer._parameters)
            {
                this._composer = composer;


                this._bucket = bucket;

                if (entryPointId > -1)
                    entryPoint = this.NodeCache.GetNode(entryPointId);

            }

            internal TItem GetItem(long externalID)
            {
                return this._composer._parameters.Storage.GetItem(externalID, this._composer.GetVectorbyExternalId);
                
            }
                       

            /// <summary>
            /// Initializes a new instance of the <see cref="Graph"/> class.
            /// </summary>            
            /// <param name="parameters">The parameters of the algorithm.</param>
            
            public Graph( Parameters parameters)
            {
                this.Parameters = parameters;
               
                this.DistanceCache=new DistanceCache<TDistance>();
                this.NodeCache = new NodeCache(this);

                switch (this.Parameters.NeighbourHeuristic)
                {
                    case NeighbourSelectionHeuristic.SelectHeuristic:
                        this.NewNode = (id, externalId, item, level, fromDB) => new NodeAlg4(id, externalId, item, level, this, fromDB);
                        break;

                    case NeighbourSelectionHeuristic.SelectSimple:
                    default:
                        this.NewNode = (id, externalId, item, level, fromDB) => new NodeAlg3(id, externalId, item, level, this, fromDB);
                        break;
                }

               
            }

            

            /// <summary>
            /// Gets the node factory associated with the graph.
            /// The node construction arguments are:
            /// 1st: int -> the id of the new node;
            /// 2nd: TItem -> the item to attach to the node;
            /// 3rd: int -> the level of the node.
            /// </summary>
            public Func<int, long, TItem, int, bool, Node> NewNode { get; private set; }

            public int Count { get; set; } = 0;

            Utils.FastRandom RandomGenerator = new Utils.FastRandom(42);
          
            public bool Changed = false;

            public void Flush()
            {
                if(_bucket!=null)
                {
                    //System.Diagnostics.Debug.WriteLine($"[DBREEZE:] Graph.Flush() START - BucketId={this._bucket.BucketId}, Count={this.Count}");
                    
                    //bool nodesFlushed = this.NodeCache.Flush();
                    if (this.NodeCache.Flush())
                        this.Changed = true;

                    //System.Diagnostics.Debug.WriteLine($"[DBREEZE:] Graph.Flush() - NodesFlushed={nodesFlushed}, Changed={this.Changed}");

                    this.NodeCache.Clear();
#if DBREEZE_VECTOR_CYCLES
                    // AddItems traverses the entry object directly. Keep that
                    // same object in the write set for subsequent edge edits.
                    if (entryPoint != null)
                    {
                        entryPoint.Changed = false;
                        this.NodeCache.AddNode(entryPoint);
                    }
#endif
                    
                    // Ensure bucket metadata is always saved when graph has data
                    // This fixes the issue where Count changes weren't being persisted
                    //if (this.Count > 0)
                    //    this.Changed = true;
                    
                    //System.Diagnostics.Debug.WriteLine($"[DBREEZE:] Graph.Flush() END - Changed={this.Changed}, entryPoint.Id={this.entryPoint?.Id ?? -1}");
                }
            }
            
            /// <summary>
            /// 
            /// </summary>
            /// <param name="items"></param>
            /// <param name="clearDistanceCache"></param>
            public void AddItems(IList<(long externalId, TItem item)> items, bool clearDistanceCache = true)
            {
                if (!items?.Any() ?? false)
                    return;

                //Console.WriteLine($"[DBREEZE:] Graph.AddItems() START - BucketId={this._bucket.BucketId}, CurrentCount={this.Count}, AddingItems={items.Count}, CurrentEntryPoint={this.entryPoint?.Id ?? -1}");

                Node entryPoint = this.entryPoint;
                int ii = 0;
                var qIter = (items.Count + this.Count);
#if DBREEZE_VECTOR_CYCLES
                // The ordinary local path owns immutable coordinates during this
                // batch. Replacements, callbacks and heuristic pruning keep the
                // original lookup order and pairwise cache.
                if (items.Count >= 32 && qIter is >= 64 and <= 262144 && _bucket.DeletedCount == 0 &&
                    _composer.GetVectorbyExternalId == null &&
                    Parameters.NeighbourHeuristic == NeighbourSelectionHeuristic.SelectSimple)
                    Walk = new GraphWalk(this, capacity: qIter);
                else
                    Walk = null;
#endif

                if (entryPoint == null)
                {
                    var lItem = items[this.Count];
                    lItem.item = this._composer._normalize(lItem.item);
                      
                    entryPoint = this.NewNode(this.Count, lItem.externalId, lItem.item, RandomLevel(this.RandomGenerator, this.Parameters.LevelLambda), false);
                    //Adding to DB
                    this.Parameters.Storage.AddItem(lItem.externalId, this._bucket.BucketId, this.Count, lItem.item);

                    //Console.WriteLine($"[DBREEZE:] Graph.AddItems() - Created NEW EntryPoint: NodeId={entryPoint.Id}, ExternalId={entryPoint.ExternalId}, MaxLevel={entryPoint.MaxLevel}");

                    this.Count++;
                    ii++;
                   
                }

                
                for (int id = Count; id < qIter; ++id)
                {
                    /*
                     * W ← ∅ // list for the currently found nearest elements
                     * ep ← get enter point for hnsw
                     * L ← level of ep // top layer for hnsw
                     * l ← ⌊-ln(unif(0..1))∙mL⌋ // new element’s level
                     * for lc ← L … l+1
                     *   W ← SEARCH-LAYER(q, ep, ef=1, lc)
                     *   ep ← get the nearest element from W to q
                     * for lc ← min(L, l) … 0
                     *   W ← SEARCH-LAYER(q, ep, efConstruction, lc)
                     *   neighbors ← SELECT-NEIGHBORS(q, W, M, lc) // alg. 3 or alg. 4
                     *     for each e ∈ neighbors // shrink connections if needed
                     *       eConn ← neighbourhood(e) at layer lc
                     *       if │eConn│ > Mmax // shrink connections of e if lc = 0 then Mmax = Mmax0
                     *         eNewConn ← SELECT-NEIGHBORS(e, eConn, Mmax, lc) // alg. 3 or alg. 4
                     *         set neighbourhood(e) at layer lc to eNewConn
                     *   ep ← W
                     * if l > L
                     *   set enter point for hnsw to q
                     */

                    // zoom in and find the best peer on the same level as newNode
                    var bestPeer = entryPoint;
                    var lItem = items[ii];
                    lItem.item = this._composer._normalize(lItem.item);
                   
                    var newNode = this.NewNode(id, lItem.externalId, lItem.item, RandomLevel(this.RandomGenerator, this.Parameters.LevelLambda), false);

                    //Adding to DB
                    this.Parameters.Storage.AddItem(lItem.externalId, this._bucket.BucketId, id, lItem.item);

                    for (int level = bestPeer.MaxLevel; level > newNode.MaxLevel; --level)
                    {
                        bestPeer = KNearestAtLevel(bestPeer, newNode, 1, level).Single();
                    }

                    // connecting new node to the small world
                    for (int level = Math.Min(newNode.MaxLevel, entryPoint.MaxLevel); level >= 0; --level)
                    {
                        var potentialNeighbours = KNearestAtLevel(bestPeer, newNode, this.Parameters.ConstructionPruning, level);
                        var bestNeighbours = newNode.SelectBestForConnecting(potentialNeighbours);

                        foreach (var newNeighbour in bestNeighbours)
                        {
                            newNode.AddConnection(newNeighbour, level);
                            newNeighbour.AddConnection(newNode, level);

                            // if distance from newNode to newNeighbour is better than to bestPeer => update bestPeer
                            if (DLt(newNode.From(newNeighbour), newNode.From(bestPeer)))
                            {
                                bestPeer = newNeighbour;
                            }
                        }
                    }

                    // zoom out to the highest level
                    if (newNode.MaxLevel > entryPoint.MaxLevel)
                    {
                        // Ensure old entryPoint remains connected to maintain graph connectivity
                        // When a new node becomes entryPoint due to higher level, we must ensure
                        // the old entryPoint is reachable from the new one at level 0
                        var oldEntryPoint = entryPoint;
                        entryPoint = newNode;
                        
#if DBREEZE_VECTOR_CYCLES
                        // A naturally selected edge can still be pruned on either side.
                        newNode.ProtectConnection(oldEntryPoint.Id, 0);
                        oldEntryPoint.ProtectConnection(newNode.Id, 0);
#else
                        //Console.WriteLine($"[DBREEZE:] Graph.AddItems() - EntryPoint CHANGED: Old EP NodeId={oldEntryPoint.Id} (ExtId={oldEntryPoint.ExternalId}, MaxLevel={oldEntryPoint.MaxLevel}) -> New EP NodeId={newNode.Id} (ExtId={newNode.ExternalId}, MaxLevel={newNode.MaxLevel})");
                        
                        // Add bidirectional connection between new and old entryPoint at level 0
                        // to prevent graph fragmentation
                        if (oldEntryPoint.Id != newNode.Id)
                        {
                            // Check if connection already exists (it might from earlier neighbor search)
                            bool alreadyConnected = newNode.GetConnections(0).Any(n => n.Id == oldEntryPoint.Id);
                            
                            //Console.WriteLine($"[DBREEZE:] Graph.AddItems() - Checking connections: NewNode has {newNode.GetConnections(0).Count()} connections at level 0, alreadyConnected={alreadyConnected}");
                            
                            if (!alreadyConnected)
                            {
                                // Protect bidirectional connection to maintain graph connectivity
                                // When entryPoint changes, we must ensure the old entryPoint remains reachable.
                                // Mark this connection as protected so SelectBestForConnecting won't remove it.
                                
                                // Ensure oldEntryPoint is in NodeCache so modifications get flushed
                                this.NodeCache.AddNode(oldEntryPoint);
                                
                                // Protect connection from newNode to oldEntryPoint
                                newNode.ProtectConnection(oldEntryPoint.Id, 0);
                                
                                // Protect connection from oldEntryPoint to newNode
                                oldEntryPoint.ProtectConnection(newNode.Id, 0);
                                
                                // Now add the connections - they will be protected from pruning
                                if (!newNode.Connections[0].Contains(oldEntryPoint.Id))
                                {
                                    newNode.Connections[0].Add(oldEntryPoint.Id);
                                    newNode.Changed = true;                                }
                                
                                if (!oldEntryPoint.Connections[0].Contains(newNode.Id))
                                {
                                    oldEntryPoint.Connections[0].Add(newNode.Id);
                                    oldEntryPoint.Changed = true;
                                }
                                
                                //Console.WriteLine($"[DBREEZE:] Graph.AddItems() - PROTECTED BIDIRECTIONAL connection: new EP {newNode.Id} connections[0]={newNode.Connections[0].Count}, old EP {oldEntryPoint.Id} connections[0]={oldEntryPoint.Connections[0].Count}");
                            }
                            else
                            {
                                //Console.WriteLine($"[DBREEZE:] Graph.AddItems() - Connection already exists between new EP {newNode.Id} and old EP {oldEntryPoint.Id}");
                            }
                        }
#endif
                    }

                    Count++;
                    ii++;
                }

                // construction is done
                this.entryPoint = entryPoint;

                //Console.WriteLine($"[DBREEZE:] Graph.AddItems() END - FinalCount={this.Count}, FinalEntryPoint={this.entryPoint?.Id ?? -1}, EntryPt_MaxLevel={this.entryPoint?.MaxLevel ?? -1}");

                if(clearDistanceCache)
                    this.DistanceCache.Clear();
            }

            /// <summary>
            /// Get k nearest items for a given one.
            /// Contains implementation of K-NN-SEARCH(hnsw, q, K, ef) algorithm.
            /// Article: Section 4. Algorithm 5.
            /// </summary>
            /// <param name="destination">The given node to get the nearest neighbourhood for.</param>
            /// <param name="k">The size of the neighbourhood.</param>
            /// <param name="ignoreDeletedNode">FOR SEMANTIC SEARCH ONLY, not for adding, or finsing best peer</param>
            /// <returns>The list of the nearest neighbours.</returns>
            public IList<Node> KNearest(Node destination, int k, bool ignoreDeletedNode = false)
            {
                //Console.WriteLine($"[DBREEZE:] KNearest START - BucketId={this._bucket.BucketId}, Count={this.Count}, EntryPoint.Id={this.entryPoint?.Id ?? -1}, EntryPoint.ExternalId={this.entryPoint?.ExternalId ?? 0}, k={k}");
                //Console.WriteLine($"[DBREEZE:] KNearest - EntryPoint connections[0].Count={this.entryPoint.Connections[0].Count}, contains Node0={this.entryPoint.Connections[0].Contains(0)}");
                
                var bestPeer = this.entryPoint;
                for (int level = this.entryPoint.MaxLevel; level > 0; --level)
                {
                    bestPeer = KNearestAtLevel(bestPeer, destination, 1, level).Single();
                }

#if DBREEZE_VECTOR_CYCLES
                k = Math.Min(k, Count);
                if (_bucket.DeletedCount == 0)
                    return KNearestAtLevel(bestPeer, destination, k, 0);
                return SearchWithDeletions(bestPeer, destination, k, ignoreDeletedNode);
#else
                if(!ignoreDeletedNode)
                    return KNearestAtLevel(bestPeer, destination, k, 0);
                else
                {
                    return KNearestAtLevel(bestPeer, destination, k, 0).Where(r=>!r.Deleted).ToList();
                }

                //System.Diagnostics.Debug.WriteLine($"[DBREEZE:] KNearest END - Found {results.Count} nodes. NodeIds: [{string.Join(", ", results.Select(n => n.Id))}]");
#endif
            }

#if DBREEZE_VECTOR_CYCLES
            // At level zero only eligible results set the distance cutoff.
            // During construction and upper-level navigation all nodes compete.
            private static List<Node> SearchWithDeletions(Node start, Node destination, int k, bool ignoreDeleted)
            {
                IComparer<Node> closer = destination;
                var results = new BinaryHeap<Node>(new List<Node>(k + 1), closer);
                var candidates = new BinaryHeap<Node>(new List<Node> { start }, closer.Reverse());
                var visited = new HashSet<int> { start.Id };

                bool Eligible(Node node) => !node.Deleted ||
                    (!ignoreDeleted && node.Graph._composer.IsCurrentNode(node));

                if (Eligible(start)) results.Push(start);
                while (candidates.Count != 0)
                {
                    var current = candidates.Pop();
                    if (results.Count == k && DGt(destination.From(current), destination.From(results.Peek())))
                        break;
                    foreach (var next in current.GetConnections(0))
                    {
                        if (!visited.Add(next.Id)) continue;
                        if (results.Count == k && !DLt(destination.From(next), destination.From(results.Peek())))
                            continue;
                        candidates.Push(next);
                        if (!Eligible(next)) continue;
                        results.Push(next);
                        if (results.Count > k) results.Pop();
                    }
                }
                return results.Buffer;
            }
#endif



            /// <summary>
            /// The implementaiton of SEARCH-LAYER(q, ep, ef, lc) algorithm.
            /// Article: Section 4. Algorithm 2.
            /// </summary>
            /// <param name="entryPoint">The entry point for the search.</param>
            /// <param name="destination">The search target.</param>
            /// <param name="k">The number of the nearest neighbours to get from the layer.</param>
            /// <param name="level">Level of the layer.</param>            
            /// <returns>The list of the nearest neighbours at the level.</returns>
            private static List<Node> KNearestAtLevel(Node entryPoint, Node destination, int k, int level)
            {
                /*
                 * v ← ep // set of visited elements
                 * C ← ep // set of candidates
                 * W ← ep // dynamic list of found nearest neighbors
                 * while │C│ > 0
                 *   c ← extract nearest element from C to q
                 *   f ← get furthest element from W to q
                 *   if distance(c, q) > distance(f, q)
                 *     break // all elements in W are evaluated
                 *   for each e ∈ neighbourhood(c) at layer lc // update C and W
                 *     if e ∉ v
                 *       v ← v ⋃ e
                 *       f ← get furthest element from W to q
                 *       if distance(e, q) < distance(f, q) or │W│ < ef
                 *         C ← C ⋃ e
                 *         W ← W ⋃ e
                 *         if │W│ > ef
                 *           remove furthest element from W to q
                 * return W
                 */

                // prepare tools
#if DBREEZE_VECTOR_CYCLES
                if (destination.Id >= 0 && destination.Graph.Walk is { } walk)
                {
                    var found = walk.Search(entryPoint, destination, k, level);
                    if (found != null) return found;
                    destination.Graph.Walk = null;
                }
#endif
                IComparer<Node> closerIsLess = destination;//.TravelingCosts;
                IComparer<Node> fartherIsLess = closerIsLess.Reverse();

                // prepare heaps
                var resultHeap = new BinaryHeap<Node>(new List<Node>(k + 1) { entryPoint }, closerIsLess);
                var expansionHeap = new BinaryHeap<Node>(new List<Node>() { entryPoint }, fartherIsLess);

                // run bfs
                var visited = new HashSet<int>() { entryPoint.Id };
                while (expansionHeap.Count > 0)
                {
                    // get next candidate to check and expand
                    var toExpand = expansionHeap.Pop();
                    var farthestResult = resultHeap.Peek();
                    if (DGt(destination.From(toExpand), destination.From(farthestResult)))
                    {
                        // the closest candidate is farther than farthest result
                        break;
                    }

                    // expand candidate
                    foreach (var neighbour in toExpand.GetConnections(level))
                    {
                        if (!visited.Contains(neighbour.Id))
                        {
                            // Always add to expansion heap for traversal, even if deleted
                            // (deleted nodes may have non-deleted children)
                            farthestResult = resultHeap.Peek();
                            if (resultHeap.Count < k
                            || DLt(destination.From(neighbour), destination.From(farthestResult)))
                            {
                                expansionHeap.Push(neighbour);
                                resultHeap.Push(neighbour);
                                if (resultHeap.Count > k)
                                {
                                    resultHeap.Pop();
                                }
                            }

                            // update visited list
                            visited.Add(neighbour.Id);
                        }
                    }
                }

                return resultHeap.Buffer;
            }

            /// <summary>
            /// Get k nearest items for a given one using yieldable enumeration.
            /// Results are yielded as they are found in order of increasing distance.
            /// </summary>
            /// <param name="destination">The given node to get the nearest neighbourhood for.</param>
            /// <param name="bufferSize">The size of the buffer for yielding results. Larger values reduce sorting overhead.</param>
            /// <param name="ignoreDeletedNode">ignores soft-delted nodes in the output</param>
            /// <returns>The nearest neighbours yielded in order of increasing distance.</returns>
            public IEnumerable<Node> KNearestYieldable(Node destination, int bufferSize = 100, bool ignoreDeletedNode = false)
            {
                var bestPeer = this.entryPoint;
                for (int level = this.entryPoint.MaxLevel; level > 0; --level)
                {
                    // For upper levels, we still need single result, use non-yieldable version
                    bestPeer = KNearestAtLevel(bestPeer, destination, 1, level).Single();
                }

                // Use yieldable version for level 0 with bounded buffer
                foreach (var node in KNearestAtLevelYieldable(bestPeer, destination, bufferSize, 0))
                {
                    if (!(ignoreDeletedNode && node.Deleted))
                        yield return node;
                }
            }

            /// <summary>
            /// The yieldable implementation of SEARCH-LAYER(q, ep, ef, lc) algorithm.
            /// Uses bounded buffer streaming to avoid excessive memory usage with large k.
            /// Results are yielded in order of increasing distance.
            /// </summary>
            /// <param name="entryPoint">The entry point for the search.</param>
            /// <param name="destination">The search target.</param>
            /// <param name="bufferSize">The buffer size for batch yielding. When buffer exceeds this, results are yielded.</param>
            /// <param name="level">Level of the layer.</param>
            /// <returns>The nearest neighbours at the level yielded in order of increasing distance.</returns>
            private static IEnumerable<Node> KNearestAtLevelYieldable(Node entryPoint, Node destination, int bufferSize, int level)
            {
                // prepare tools
                IComparer<Node> closerIsLess = destination;
                IComparer<Node> fartherIsLess = closerIsLess.Reverse();

                // prepare heaps - use small initial capacity, grows dynamically
                var resultHeap = new BinaryHeap<Node>(new List<Node> { entryPoint }, closerIsLess);
                var expansionHeap = new BinaryHeap<Node>(new List<Node> { entryPoint }, fartherIsLess);

                // run bfs
                var visited = new HashSet<int> { entryPoint.Id };
                
                while (expansionHeap.Count > 0)
                {
                    // get next candidate to check and expand
                    var toExpand = expansionHeap.Pop();
                    var farthestResult = resultHeap.Peek();
                    
                    if (DGt(destination.From(toExpand), destination.From(farthestResult)))
                    {
                        // the closest candidate is farther than farthest result
                        // Yield remaining results before breaking
                        foreach (var node in YieldBufferResults(resultHeap, destination))
                        {
                            yield return node;
                        }
                        yield break;
                    }

                    // expand candidate
                    foreach (var neighbour in toExpand.GetConnections(level))
                    {
                        if (!visited.Contains(neighbour.Id))
                        {
                            // Always add to expansion heap for traversal, even if deleted
                            // (deleted nodes may have non-deleted children)
                            farthestResult = resultHeap.Peek();
                            if (DLt(destination.From(neighbour), destination.From(farthestResult)))
                            {
                                expansionHeap.Push(neighbour);
                                
                                // Only add to result heap if not deleted
                                if (!neighbour.Deleted)
                                {
                                    resultHeap.Push(neighbour);
                                    
                                    // When buffer exceeds threshold, yield sorted results
                                    if (resultHeap.Count > bufferSize)
                                    {
                                        // Yield all but the farthest (keep it as boundary marker)
                                        foreach (var node in YieldBufferResults(resultHeap, destination, keepOne: true))
                                        {
                                            yield return node;
                                        }
                                    }
                                }
                            }

                            // update visited list
                            visited.Add(neighbour.Id);
                        }
                    }
                }

                // Yield any remaining results
                foreach (var node in YieldBufferResults(resultHeap, destination))
                {
                    yield return node;
                }
            }

            /// <summary>
            /// Helper method to yield buffer results in sorted order.
            /// </summary>
            /// <param name="resultHeap">The result heap containing nodes.</param>
            /// <param name="destination">The destination node for distance calculation.</param>
            /// <param name="keepOne">If true, keeps the farthest element in the heap.</param>
            /// <returns>Nodes in order of increasing distance.</returns>
            private static IEnumerable<Node> YieldBufferResults(BinaryHeap<Node> resultHeap, Node destination, bool keepOne = false)
            {
                if (resultHeap.Count == 0)
                    yield break;

                // Sort by distance (ascending) - extract all from heap
                var sorted = resultHeap.Buffer
                    .Select(n => new { Node = n, Distance = destination.From(n) })
                    .OrderBy(x => x.Distance)
                    .ToList();

                // Clear the heap
                resultHeap.Buffer.Clear();

                int yieldCount = keepOne ? sorted.Count - 1 : sorted.Count;
                
                // Yield the closest ones
                for (int i = 0; i < yieldCount; i++)
                {
                    yield return sorted[i].Node;
                }

                // If keeping one, push the farthest back into the heap
                if (keepOne && sorted.Count > 0)
                {
                    resultHeap.Push(sorted[sorted.Count - 1].Node);
                }
            }

            /// <summary>
            /// Gets the level for the layer.
            /// </summary>
            /// <param name="generator">The random numbers generator.</param>
            /// <param name="lambda">Poisson lambda.</param>
            /// <returns>The level value.</returns>
            private static int RandomLevel(Utils.FastRandom generator, double lambda)
            {   
                var r = -Math.Log(generator.NextDouble()) * lambda;
                return (int)r;
            }
        }
    }
}
#endif
