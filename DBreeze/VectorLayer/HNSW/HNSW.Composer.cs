/*
  Copyright https://github.com/wlou/HNSW.Net MIT License
  Copyright (C) 2012 dbreeze.tiesky.com / Oleksiy Solovyov / Ivars Sudmalis.
  It's a free software for those who think that it should be free.
*/

#if NET6FUNC || NET472
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DBreeze.Utils;



namespace DBreeze.HNSW
{
#if DBREEZE_VECTOR_CYCLES
    // Prefixes 2, 3 and 4 identify nodes, buckets and external IDs.
    // They belong to the table and contain no coordinate type.
    internal interface IVectorMetadata
    {
        long Count(bool onlyDeletedCount);
        void RemoveItems(List<long> externalIds);
        void Flush();
        bool CanYieldBuckets { get; }
        void TransferBucketsTo(IVectorMetadata next);
    }
#endif

    internal partial class SmallWorld<TItem, TDistance>
    {       
        public class Composer
#if DBREEZE_VECTOR_CYCLES
            : IVectorMetadata
#endif
        {
            internal SmallWorld<TItem, TDistance>.Parameters _parameters;
            internal Func<TItem, TItem, TDistance> _distance;
            internal Func<TItem, TItem> _normalize;
            
            internal InstanceManager InstanceManager = null;
            internal BucketManager BucketManager = null;

            ReaderWriterLockSlim _lock = new ReaderWriterLockSlim();

            int InsertBatchSize = 1000; //1000 items at once
            internal float AutomaticProcessorCountChoiceInProcent = 0.7f;
            internal int MaxItemsInBucket = 100000;

            /// <summary>
            /// Function to get embeddings from outer table by ExternalId.
            /// In case if it is NULL, we also Adding vectors inside Storage.TableVectors
            /// </summary>
            internal Func<long, TItem> GetVectorbyExternalId;

            /// <summary>
            /// TurboQuant configuration for quantized storage.
            /// Null or BitWidth=0 means full precision (backward compatible).
            /// </summary>
            internal TurboQuantParams TurboQuantParams = null;



#if DBREEZE_VECTOR_CYCLES
            private IVectorMetadata _metadataOwner;
            private bool _inserted;
            internal IVectorMetadata Metadata => _metadataOwner ?? this;

            // Inserts can leave dirty nodes in a typed graph until Commit.
            // A successful soft delete has already flushed to the transaction.
            bool IVectorMetadata.CanYieldBuckets => !_inserted && !_lock.IsReadLockHeld;

            void IVectorMetadata.TransferBucketsTo(IVectorMetadata next)
            {
                // Search workers keep the last bucket for a later insert.
                // Its ID may occur again in a freshly loaded graph.
                foreach (var instance in InstanceManager.CInstances)
                    instance.ForgetBucket();
                _parameters.Storage.ClearItemsCache();
                _metadataOwner = next;
                BucketManager = null;
            }

            internal void ActivateCoordinates()
            {
                var previous = _metadataOwner;
                if (previous == null) return;
                if (!previous.CanYieldBuckets)
                    throw new InvalidOperationException(
                        $"HNSW table '{_parameters.Storage.TableName}' already uses another coordinate type for insertion or an active enumeration.");

                // A count or deletion may have bound the opposite precision
                // first. Reload its current transaction view only on a switch.
                // Keep both sets of options, but exactly one set of buckets.
                var buckets = new BucketManager(this);
                previous.TransferBucketsTo(this);
                BucketManager = buckets;
                _metadataOwner = null;
            }
#endif

            public Composer(Parameters parameters, int instanceQuantity = 0, Func<long, TItem> GetVectorbyExternalId = null
#if DBREEZE_VECTOR_CYCLES
                , IVectorMetadata metadataOwner = null
#endif
                )
            {
                if (parameters.Storage == null)
                    throw new Exception("HNSW. Storage is null"); //Or create default Storage

                this.GetVectorbyExternalId = GetVectorbyExternalId;

                this._parameters = parameters;
                //this._distance = distance;
                this._distance = parameters.Storage.GetDistanceFunction();
                this._normalize = parameters.Storage.GetNormalizeFunction();                
                this.InstanceManager = new InstanceManager(this, instanceQuantity);
#if DBREEZE_VECTOR_CYCLES
                _metadataOwner = metadataOwner;
                if (metadataOwner == null)
                    BucketManager = new BucketManager(this);
#else
                this.BucketManager = new BucketManager(this);
#endif
                
            }

            IEnumerable<List<(long externalId, TItem item)>> Batcher(IList<(long externalId, TItem item)> items)
            {
                List<(long externalId, TItem item)> currentBatch = new List<(long externalId, TItem item)>();
                int curBatch = 0;
                foreach(var item in items)
                {
                    if (curBatch >= this.InsertBatchSize)
                    {
                        yield return currentBatch;
                        currentBatch = new List<(long externalId, TItem item)>();                        
                        curBatch = 0;
                    }
                    currentBatch.Add(item);
                    curBatch++;
                }
                if(currentBatch.Count>0)
                    yield return currentBatch;
            }

#if DBREEZE_VECTOR_CYCLES
            // The address is only a lookup hint. A failed insert on an older
            // writer could leave two external IDs pointing to the same node.
            private Node ResolveExternalNode(long externalId, byte[] address, out Bucket bucket)
            {
                if (address == null || address.Length != 8)
                    throw new InvalidDataException(
                        $"HNSW table '{_parameters.Storage.TableName}': invalid address for external ID {externalId}.");

                int bucketId = ReadSortableInt32BigEndian(address, 0);
                int nodeId = ReadSortableInt32BigEndian(address, 4);
                bucket = BucketManager.GetSearchBucket(bucketId);
                if ((uint)nodeId >= (uint)bucket.Count)
                    throw new InvalidDataException(
                        $"HNSW table '{_parameters.Storage.TableName}': external ID {externalId} points outside bucket {bucketId} at node {nodeId}.");

                var node = bucket.Graph.NodeCache.GetNode(nodeId);
                if (node.ExternalId != externalId)
                    throw new InvalidDataException(
                        $"HNSW table '{_parameters.Storage.TableName}': external ID {externalId} points to node {nodeId} in bucket {bucketId} owned by {node.ExternalId}.");
                return node;
            }

            // Coordinates and the external index refer to the current node.
            // A superseded node still connects the graph, but has no separate
            // version of its vector to return, even in a search including deletions.
            internal bool IsCurrentNode(Node node)
            {
                var storage = _parameters.Storage;
                byte[] address = storage.tran.ReadVectorValue(storage.TableName, 4.ToIndex(node.ExternalId));
                return address != null && address.Length == 8 &&
                    ReadSortableInt32BigEndian(address, 0) == node.Graph._bucket.BucketId &&
                    ReadSortableInt32BigEndian(address, 4) == node.Id;
            }

            // Both callers hold the composer write lock. Replacements need
            // only one index lookup, even when the previous item exists.
            private void RemoveItem(long externalId, bool replacing = false)
            {
                var storage = _parameters.Storage;
                var row = storage.tran.Select<byte[], byte[]>(storage.TableName, 4.ToIndex(externalId));
                if (!row.Exists) return;

                var node = ResolveExternalNode(externalId, row.Value, out var bucket);
                if (replacing) storage.MarkReplacement(externalId);
                if (node.Deleted) return;

                // A clean entry point can outlive a raw deletion of its record
                // in the same transaction. Do not write it back from the cache.
                if (node == bucket.Graph.entryPoint && !node.Changed &&
                    !storage.tran.Select<byte[], byte[]>(storage.TableName, 2.ToIndex(bucket.BucketId, node.Id)).Exists)
                    throw new InvalidDataException(
                        $"HNSW table '{storage.TableName}': missing entry node {node.Id} in bucket {bucket.BucketId}.");

                node.Deleted = true;
                node.Changed = true;
                bucket.DeletedCount++;
                bucket.Graph.Changed = true;
            }
#else
            /// <summary>
            /// Checks if an external ID already exists in the index.
            /// Key format: 4.ToIndex(externalId) -> Value: bucketId (4 bytes) + nodeId (4 bytes)
            /// </summary>
            /// <param name="externalId">The external ID to check</param>
            /// <returns>True if the external ID exists, false otherwise</returns>
            private bool ExternalIdExists(long externalId)
            {
                var row = this._parameters.Storage.tran.Select<byte[], byte[]>(
                    this._parameters.Storage.TableName,
                    4.ToIndex(externalId));
                return row.Exists;
            }
                       

#endif
            public void AddItems(IList<(long externalId, TItem item)> items, bool clearDistanceCache = true)
            {
                if (items == null || items.Count == 0) return;

                foreach (var batch in Batcher(items))
                {
                    _lock.EnterWriteLock();
                    try
                    {
#if DBREEZE_VECTOR_CYCLES
                        foreach (var item in batch)
                            RemoveItem(item.externalId, replacing: true);
#else
                        // Check for duplicate externalIds and soft-delete existing ones before adding new ones
                        var duplicateExternalIds = new List<long>();
                        foreach (var item in batch)
                        {
                            if (ExternalIdExists(item.externalId))
                            {
                                duplicateExternalIds.Add(item.externalId);
                            }
                        }

                        // Soft-delete existing nodes with duplicate externalIds (without lock since we already hold it)
                        if (duplicateExternalIds.Count > 0)
                        {
                            RemoveItemsInternal(duplicateExternalIds);
                        }

#endif
                        int totalItems = batch.Count;
                        int effectiveInstanceQuantity = Math.Min(InstanceManager.InstanceQuantity, totalItems);
                        if (effectiveInstanceQuantity <= 0) return;
                                              
                        var partitioner = Partitioner.Create(0, totalItems, (totalItems + effectiveInstanceQuantity - 1) / effectiveInstanceQuantity);

                        Parallel.ForEach(partitioner, range =>
                        {
                            int instanceIndex = range.Item1 / ((totalItems + effectiveInstanceQuantity - 1) / effectiveInstanceQuantity);
                            var instance = InstanceManager.CInstances[instanceIndex];
                            var chunkItems = batch.Skip(range.Item1).Take(range.Item2 - range.Item1).ToList();
                            var graph = instance.GetInsertBucket();
#if DBREEZE_VECTOR_CYCLES && DBREEZE_DURABILITY_TEST_HOOKS
                            DBreeze.Storage.DurabilityTestHooks.Hit($"hnsw.writer.{instanceIndex}.{graph._bucket.BucketId}.{graph.Count}");
#endif
#if DBREEZE_VECTOR_CYCLES
                            // Keep borrowed coordinates and sorted reverse edges
                            // private to one worker and one insertion batch.
                            try { graph.AddItems(chunkItems, clearDistanceCache); }
                            finally { graph.Walk = null; }
#else
                            graph.AddItems(chunkItems, clearDistanceCache);
#endif
                        });

                        //Flushing items
                        this._parameters.Storage.FlushAddItems(this.GetVectorbyExternalId != null);
#if DBREEZE_VECTOR_CYCLES
                        _inserted = true;
#endif
                    }
                    finally
                    {
                        _lock.ExitWriteLock();
                    }
                }
            }

            /// <summary>
            /// Marks items as deleted (soft delete) by their external IDs.
            /// Acquires a write lock and delegates to RemoveItemsInternal for the actual deletion.
            /// </summary>
            /// <param name="externalIds"></param>
            public void RemoveItems(List<long> externalIds)
            {
                if (externalIds == null || externalIds.Count == 0) return;

                _lock.EnterWriteLock();
                try
                {
#if DBREEZE_VECTOR_CYCLES
                    foreach (var externalId in externalIds)
                        RemoveItem(externalId);
#else
                    RemoveItemsInternal(externalIds);
#endif
                }
                finally
                {
                    _lock.ExitWriteLock();
                }
            }

#if !DBREEZE_VECTOR_CYCLES
            /// <summary>
            /// Internal version of RemoveItems - marks items as deleted without acquiring lock.
            /// Assumes the caller already holds the write lock.
            /// Used by AddItems to soft-delete duplicate externalIds.
            /// </summary>
            /// <param name="externalIds"></param>
            private void RemoveItemsInternal(List<long> externalIds)
            {
                if (externalIds == null || externalIds.Count == 0) return;

                foreach (var externalId in externalIds)
                {
                    // Look up bucket and node ID for this external ID
                    // Key format: 4.ToIndex(externalId) -> Value: bucketId (4 bytes) + nodeId (4 bytes)
                    var row = this._parameters.Storage.tran.Select<byte[], byte[]>(
                        this._parameters.Storage.TableName,
                        4.ToIndex(externalId));

                    if (row.Exists)
                    {
                        var bucketId = row.Value.Substring(0, 4).To_Int32_BigEndian();
                        var nodeId = row.Value.Substring(4, 4).To_Int32_BigEndian();

                        // Get the bucket and load the node
                        var bucket = this.BucketManager.GetSearchBucket(bucketId);
                        var node = bucket.Graph.NodeCache.GetNode(nodeId);

                        // Mark as deleted if not already deleted
                        if (!node.Deleted)
                        {
                            node.Deleted = true;
                            node.Changed = true;
                            bucket.DeletedCount++;
                            bucket.Graph.Changed = true;
                        }
                    }
                }
            }
#endif

            /// <summary>
            /// 
            /// </summary>
            /// <param name="item"></param>
            /// <param name="k"></param>
            /// <param name="clearDistanceCache"></param>
            /// <param name="ignoreDeleted"></param>
            /// <returns></returns>
            public IEnumerable<SmallWorld<TItem, TDistance>.KNNSearchResult> KNNSearch(TItem item, int k, bool clearDistanceCache = true, bool ignoreDeleted = false)
            {                
                item = this._normalize(item);

                _lock.EnterReadLock();
                try
                {
                    if (k <= 0)
                        k = 1;

                    ReaderWriterLockSlim _sync = new ReaderWriterLockSlim();
                    var priorityQueue = new PriorityQueue<KNNSearchResult, TDistance>();

                    var nonVisited = this.BucketManager.GetSearchBucketIDs();

#if DBREEZE_VECTOR_CYCLES
                    // Choose the read workspace on the transaction owner thread,
                    // before dispatch. Multiple buckets retain independent workers.
                    var readWalk = GetVectorbyExternalId == null && nonVisited.Count == 1
                        ? _parameters.Storage.tran.BeginVectorSearch<TItem, TDistance>(
                            _parameters.Storage.TableName, BucketManager.GetSearchBucket(nonVisited.First()).Graph, k)
                        : null;
#endif
                    Parallel.ForEach(this.InstanceManager.CInstances, instance =>
                    {
                        var localQueue = new PriorityQueue<KNNSearchResult, TDistance>();

                        while (true)
                        {
                            int bucketId = -1;
                            _sync.EnterWriteLock();
                            if (nonVisited.Count > 0)
                            {
                                bucketId = nonVisited.First();
                                nonVisited.Remove(bucketId);
                            }
                            _sync.ExitWriteLock();
                            if (bucketId != -1)
                            {
                                var graph = instance.GetSearchBucket(bucketId);

#if DBREEZE_VECTOR_CYCLES
                                try
#endif
                                {
                                    var destination = graph.NewNode(-1, uint.MaxValue, item, 0, false);
#if DBREEZE_VECTOR_CYCLES
                                    if (readWalk != null && readWalk.TryQuery(destination, k, localQueue))
                                        continue;
#endif
                                    var neighbourhood = graph.KNearest(destination, k, ignoreDeletedNode: ignoreDeleted);
                                    foreach (var n in neighbourhood)
                                    {
                                        var result = new KNNSearchResult
                                        {
                                            Id = n.Id,
                                            ExternalId = n.ExternalId,
#if !DBREEZE_VECTOR_CYCLES
                                            Item = n.Item,
#endif
                                            Distance = destination.From(n),
                                        };
                                        localQueue.Enqueue(result, result.Distance);
                                    }
                                }
#if DBREEZE_VECTOR_CYCLES
                                finally
                                {
                                    // Every query uses node -1. Discard partial distances
                                    // even if a coordinate loader or distance calculation failed.
                                    if (clearDistanceCache)
                                        graph.DistanceCache.Clear();
                                }
#else
                                if (clearDistanceCache)
                                    graph.DistanceCache.Clear();
#endif

                            }
                            else
                                break;
                        }

                        _sync.EnterWriteLock();
                        while (localQueue.Count>0)
                        {
                            var el = localQueue.Dequeue();
                            priorityQueue.Enqueue(el, el.Distance);
                        }
                        _sync.ExitWriteLock();

                    });

                    int u = 0;
                    while (priorityQueue.Count > 0 && u < k)
                    {
                        yield return priorityQueue.Dequeue();
                        u++;
                    }
                }
                finally
                {
                    _lock.ExitReadLock();
                }
                               
            }

            /// <summary>
            /// Per-bucket context cache for yieldable search
            /// </summary>
            private class BucketContext
            {
                public int BucketId;
                public Node Destination;
                public Bucket Bucket;
                public Graph Graph;
                public IEnumerator<Node> Iterator;
            }

            /// <summary>
            /// Yieldable KNN search that allows early termination.
            /// Uses parallel bucket iterators with bounded batch processing.
            /// Leverages all available buckets in parallel for efficient streaming results.
            /// </summary>
            /// <param name="item">The query item.</param>
            /// <param name="bufferSize">Batch size for collecting results from each bucket per cycle.</param>
            /// <param name="clearDistanceCache">Whether to clear distance cache after search.</param>
            /// <returns>Results yielded in order of increasing distance.</returns>
            public IEnumerable<SmallWorld<TItem, TDistance>.KNNSearchResult> KNNSearchYieldable(
                TItem item, 
                int bufferSize = 1000, 
                bool clearDistanceCache = true)
            {                
                item = this._normalize(item);

                _lock.EnterReadLock();
                try
                {
                    // Get bucket IDs and create cached contexts
                    var bucketIds = this.BucketManager.GetSearchBucketIDs().ToList();
                    if (bucketIds.Count == 0)
                    {
                        yield break;
                    }

                    var bucketContexts = new Dictionary<int, BucketContext>();
                    
                    // Create and cache context for each bucket while holding read lock
                    foreach (var bucketId in bucketIds)
                    {
                        var bucket = this.BucketManager.GetSearchBucket(bucketId);
                        var graph = bucket.Graph;
                        var destination = graph.NewNode(-1, uint.MaxValue, item, 0, false);
                        var iterator = graph.KNearestYieldable(destination, bufferSize).GetEnumerator();
                        
                        bucketContexts[bucketId] = new BucketContext
                        {
                            BucketId = bucketId,
                            Destination = destination,
                            Bucket = bucket,
                            Graph = graph,
                            Iterator = iterator
                        };
                    }

                    // Track active buckets
                    var activeBucketIds = new HashSet<int>(bucketIds);
                    var syncLock = new object();

                    try
                    {
                        // Main processing loop - cycles until all buckets exhausted
                        while (activeBucketIds.Count > 0)
                        {
                            // Snapshot of active buckets for this iteration
                            var bucketSnapshot = activeBucketIds.ToList();
                            
                            // Collect exhausted buckets to remove after parallel processing
                            var exhaustedBucketIds = new HashSet<int>();
                            
                            // Parallel batch collection from all active buckets
                            var batchResults = new ConcurrentBag<(KNNSearchResult result, TDistance distance)>();
                            
                            Parallel.ForEach(bucketSnapshot, bucketId =>
                            {
                                var context = bucketContexts[bucketId];
                                int collected = 0;
                                
                                // Collect up to bufferSize results from this bucket's iterator
                                while (collected < bufferSize)
                                {
                                    try
                                    {
                                        if (!context.Iterator.MoveNext())
                                        {
                                            // Iterator exhausted - mark for removal
                                            lock (syncLock)
                                            {
                                                exhaustedBucketIds.Add(bucketId);
                                            }
                                            break;
                                        }
                                        
                                        var node = context.Iterator.Current;
                                        // Note: soft delete filtering already handled in graph.KNearestYieldable
                                        var result = new KNNSearchResult
                                        {
                                            Id = node.Id,
                                            ExternalId = node.ExternalId,
                                            Item = node.Item,
                                            Distance = context.Destination.From(node),
                                        };
                                        batchResults.Add((result, result.Distance));
                                        collected++;
                                    }
                                    catch
                                    {
                                        // Iterator error - mark for removal
                                        lock (syncLock)
                                        {
                                            exhaustedBucketIds.Add(bucketId);
                                        }
                                        break;
                                    }
                                }
                            });

                            // Remove exhausted buckets after parallel processing completes
                            foreach (var bucketId in exhaustedBucketIds)
                            {
                                activeBucketIds.Remove(bucketId);
                            }

                            // Sort batch results by distance (ascending) and yield
                            var sortedBatch = batchResults
                                .OrderBy(x => x.distance)
                                .Select(x => x.result);
                            
                            foreach (var result in sortedBatch)
                            {
                                yield return result;
                            }
                        }
                    }
                    finally
                    {
                        // Clean up: dispose all iterators and clear distance caches
                        foreach (var context in bucketContexts.Values)
                        {
                            try
                            {
                                context.Iterator?.Dispose();
                                
                                if (clearDistanceCache)
                                {
                                    context.Graph.DistanceCache.Clear();
                                }
                            }
                            catch { }
                        }
                    }
                }
                finally
                {
                    _lock.ExitReadLock();
                }
            }

            /// <summary>
            /// Returns the count of non-deleted vectors in the database.
            /// </summary>
            /// <returns></returns>
            public long Count(bool onlyDeletedCount=false)
            {
#if DBREEZE_VECTOR_CYCLES
                _lock.EnterReadLock();
                try
                {
                    return BucketManager.Count(onlyDeletedCount);
                }
                finally
                {
                    _lock.ExitReadLock();
                }
#else
                long counter = 0;
                long deletedCounter = 0;

                _lock.EnterReadLock();
                try
                {
                    ReaderWriterLockSlim _sync = new ReaderWriterLockSlim();                   

                    var nonVisited = this.BucketManager.GetSearchBucketIDs();

                    Parallel.ForEach(this.InstanceManager.CInstances, instance =>
                    {
                        while (true)
                        {
                            int bucketId = -1;
                            _sync.EnterWriteLock();
                            if (nonVisited.Count > 0)
                            {
                                bucketId = nonVisited.First();
                                nonVisited.Remove(bucketId);
                            }
                            _sync.ExitWriteLock();
                            if (bucketId != -1)
                            {
                                var bucket = this.BucketManager.GetSearchBucket(bucketId);
                                Interlocked.Add(ref counter, bucket.Graph.Count);
                                Interlocked.Add(ref deletedCounter, bucket.DeletedCount);

                            }
                            else
                                break;
                        }
                    });
                }
                finally
                {
                    _lock.ExitReadLock();
                }

                if(onlyDeletedCount)
                    return deletedCounter;
                return counter - deletedCounter;
#endif

            }

            /// <summary>
            /// Gets items by external IDs, returning only non-soft-deleted items.
            /// </summary>
            /// <param name="externalIds">List of external IDs to retrieve</param>
            /// <param name="ignoreDeleted">default true</param>
            /// <returns>Enumerable of (externalId, item) tuples for non-deleted items</returns>
            public IEnumerable<(long externalId, TItem item)> GetItems(List<long> externalIds, bool ignoreDeleted = true)
            {
                if (externalIds == null || externalIds.Count == 0)
                    yield break;

                _lock.EnterReadLock();
                try
                {
                    foreach (var externalId in externalIds)
                    {
                        // Look up bucket and node ID for this external ID
                        // Key format: 4.ToIndex(externalId) -> Value: bucketId (4 bytes) + nodeId (4 bytes)
                        var row = this._parameters.Storage.tran.Select<byte[], byte[]>(
                            this._parameters.Storage.TableName,
                            4.ToIndex(externalId));

                        if (row.Exists)
                        {
#if DBREEZE_VECTOR_CYCLES
                            var node = ResolveExternalNode(externalId, row.Value, out _);
#else
                            var bucketId = row.Value.Substring(0, 4).To_Int32_BigEndian();
                            var nodeId = row.Value.Substring(4, 4).To_Int32_BigEndian();

                            // Get the bucket and load the node
                            var bucket = this.BucketManager.GetSearchBucket(bucketId);
                            var node = bucket.Graph.NodeCache.GetNode(nodeId);

#endif
                            // Only return if not soft-deleted
                            if(node != null && !(ignoreDeleted && node.Deleted))
                                yield return (externalId, node.Item);
                           
                        }
                    }
                }
                finally
                {
                    _lock.ExitReadLock();
                }
            }

            /// <summary>
            /// Gets all items from storage by scanning the external ID index.
            /// Useful for graph compaction and full data retrieval scenarios.
            /// </summary>
            /// <param name="ignoreDeleted">If true (default), only returns non-soft-deleted items</param>
            /// <returns>Enumerable of (externalId, item) tuples for all items in storage</returns>
            public IEnumerable<(long externalId, TItem item)> GetAllItems(bool ignoreDeleted = true)
            {
                _lock.EnterReadLock();
                try
                {
                    // Scan only the external ID index (key prefix 4). The same table also contains
                    // nodes, buckets and vector payloads under prefixes 2, 3 and 5..7.
                    // Key format: 4.ToIndex(externalId) -> Value: bucketId (4 bytes) + nodeId (4 bytes)
                    foreach (var row in this._parameters.Storage.tran.SelectForwardFromTo<byte[], byte[]>(
                        this._parameters.Storage.TableName, 4.ToIndex(), true, 5.ToIndex(), false))
                    {
                        byte[] keyBytes = row.Key;
                        byte[] valueBytes = row.Value;
                        if (keyBytes == null || keyBytes.Length != 9 || keyBytes[0] != 4 ||
                            valueBytes == null || valueBytes.Length != 8)
                        {
                            throw new InvalidDataException(String.Format(
                                "DBreeze.VectorLayer: malformed external ID index entry in table '{0}'; key prefix/length={1}/{2}, value length={3}.",
                                this._parameters.Storage.TableName,
                                keyBytes == null || keyBytes.Length == 0 ? -1 : keyBytes[0],
                                keyBytes == null ? -1 : keyBytes.Length,
                                valueBytes == null ? -1 : valueBytes.Length));
                        }

                        // Decode in-place to avoid three short-lived arrays per returned vector.
                        long externalId = ReadSortableInt64BigEndian(keyBytes, 1);
#if DBREEZE_VECTOR_CYCLES
                        var node = ResolveExternalNode(externalId, valueBytes, out _);
#else
                        int bucketId = ReadSortableInt32BigEndian(valueBytes, 0);
                        int nodeId = ReadSortableInt32BigEndian(valueBytes, 4);

                        // Get the bucket and load the node
                        var bucket = this.BucketManager.GetSearchBucket(bucketId);
                        var node = bucket.Graph.NodeCache.GetNode(nodeId);

#endif
                        // Only return if not soft-deleted (when ignoreDeleted is true)
                        if (node != null && !(ignoreDeleted && node.Deleted))
                        {
                            yield return (externalId, node.Item);
                        }
                    }
                }
                finally
                {
                    _lock.ExitReadLock();
                }
            }

            private static int ReadSortableInt32BigEndian(byte[] value, int offset)
            {
                uint encoded = ((uint)value[offset] << 24) |
                               ((uint)value[offset + 1] << 16) |
                               ((uint)value[offset + 2] << 8) |
                               value[offset + 3];
                return unchecked((int)(encoded ^ 0x80000000U));
            }

            private static long ReadSortableInt64BigEndian(byte[] value, int offset)
            {
                ulong encoded = ((ulong)value[offset] << 56) |
                                ((ulong)value[offset + 1] << 48) |
                                ((ulong)value[offset + 2] << 40) |
                                ((ulong)value[offset + 3] << 32) |
                                ((ulong)value[offset + 4] << 24) |
                                ((ulong)value[offset + 5] << 16) |
                                ((ulong)value[offset + 6] << 8) |
                                value[offset + 7];
                return unchecked((long)(encoded ^ 0x8000000000000000UL));
            }

            //public IEnumerable<SmallWorld<TItem, TDistance>.KNNSearchResult> KNNSearch(TItem item, int k, bool clearDistanceCache = true)
            //{
            //    _lock.EnterReadLock();
            //    try
            //    {
            //        if (k <= 0)
            //            k = 1;

            //        ReaderWriterLockSlim _sync = new ReaderWriterLockSlim();
            //        PriorityQueue<SmallWorld<TItem, TDistance>.KNNSearchResult, TDistance> priorityQueue = new();

            //        var nonVisited = this.BucketManager.GetSearchBucketIDs();

            //        Parallel.ForEach(this.InstanceManager.CInstances, instance =>
            //        {
            //            while (true)
            //            {
            //                int bucketId = -1;
            //                _sync.EnterWriteLock();
            //                if (nonVisited.Count > 0)
            //                {
            //                    bucketId = nonVisited.First();
            //                    nonVisited.Remove(bucketId);
            //                }
            //                _sync.ExitWriteLock();
            //                if (bucketId != -1)
            //                {
            //                    var graph = instance.GetSearchBucket(bucketId);

            //                    var destination = graph.NewNode(-1, uint.MaxValue, item, 0);
            //                    var neighbourhood = graph.KNearest(destination, k);
            //                    var ret = neighbourhood.Select(
            //                       n => new KNNSearchResult
            //                       {
            //                           Id = n.Id,
            //                           ExternalId = n.ExternalId,
            //                           Item = n.Item,
            //                           Distance = destination.From(n),
            //                       }).ToList();

            //                    if (clearDistanceCache)
            //                        graph.DistanceCache.Clear();

            //                    _sync.EnterWriteLock();
            //                    foreach (var el in ret)
            //                    {
            //                        priorityQueue.Enqueue(el, el.Distance);
            //                    }
            //                    _sync.ExitWriteLock();
            //                }
            //                else
            //                    break;
            //            }



            //        });

            //        int u = 0;
            //        while (priorityQueue.Count > 0 && u < k)
            //        {
            //            yield return priorityQueue.Dequeue();
            //            u++;
            //        }
            //    }
            //    finally
            //    {
            //        _lock.ExitReadLock();
            //    }

            //}


            

            public void Flush()
            {
#if DBREEZE_VECTOR_CYCLES
                // BeforeComit visits both typed bindings. Only the owner writes.
                BucketManager?.Flush();
#else
                this.BucketManager.Flush();
#endif
            }

        } //eoc Composer

        /// <summary>
        /// 
        /// </summary>
        internal class InstanceManager
        {
            public int InstanceQuantity = 1;
            public List<CInstance> CInstances = new List<CInstance>();
            public Composer _composer;

            public InstanceManager(Composer composer, int desiredInstanceQuantity = -1)
            {
                this._composer = composer;

                if (desiredInstanceQuantity > 0)
                {//manual choice
                    if (Environment.ProcessorCount < desiredInstanceQuantity)
                        InstanceQuantity = Environment.ProcessorCount;
                    else
                        InstanceQuantity = desiredInstanceQuantity;
                }
                else
                {//automatic choice - desiredInstanceQuantity<1 -                     
                    //automatic choice, taking about 70% (this._composer.AutomaticProcessorCountChoiceInProcent)
                    InstanceQuantity = Convert.ToInt32(Math.Ceiling((float)Environment.ProcessorCount * this._composer.AutomaticProcessorCountChoiceInProcent));
                }

                for (int i = 0; i < InstanceQuantity; i++)
                {
                    CInstances.Add(new CInstance(_composer));
                }

            }



        }//eoc InstanceManager

        /// <summary>
        /// 
        /// </summary>
        internal class CInstance
        {
            // Only GetInsertBucket may establish a writer reservation. A search
            // can visit any graph, including one reserved by another instance.
            Bucket _insertBucket;
            public Composer _composer;

            public CInstance(Composer composer)
            {
                this._composer = composer;
            }

#if DBREEZE_VECTOR_CYCLES
            internal void ForgetBucket() => _insertBucket = null;
#endif

            public Graph GetInsertBucket()
            {
                _insertBucket = _composer.BucketManager.GetInsertBucket(_insertBucket == null ? -1 : _insertBucket.BucketId);
                return _insertBucket.Graph;
            }

            public Graph GetSearchBucket(int bucketId)
            {
                return _composer.BucketManager.GetSearchBucket(bucketId).Graph;
            }


        }//eoc CInstance

      

        internal class Bucket
        {
            public Graph Graph = null;
            //public int BucketId = 0;
            public bool Changed = false;
            public bool InInsertUse=false;
            public int BucketId = 0;
            public int DeletedCount = 0;

            public int Count { get {
                    return this.Graph.Count;
                } }            

        }//eoc Bucket


        /// <summary>
        /// 
        /// </summary>
        internal class BucketManager
        {
            Composer _composer;
            List<Bucket> _buckets = new List<Bucket>();            
            int initialBucketId = -1; //set it up on load
            ReaderWriterLockSlim _sync=new ReaderWriterLockSlim();

            public BucketManager(Composer composer)
            {
                this._composer = composer;               
                LoadBuckets();
            }

            void LoadBuckets()
            {
               
                _sync.EnterWriteLock();

                //System.Diagnostics.Debug.WriteLine($"[DBREEZE:] LoadBuckets START - Loading from DB");

                foreach (var b in _composer._parameters.Storage.GetBuckets())
                {
                    
                    var bucket = new Bucket()
                    {
                        BucketId = b.BucketId,
                    };
                    
                    bucket.Graph = new Graph(_composer, bucket, b.EntryPointId);
                    bucket.Graph.Count = b.Count;
                    bucket.DeletedCount = b.DeletedCount;

                    //System.Diagnostics.Debug.WriteLine($"[DBREEZE:] LoadBuckets - Loaded Bucket {b.BucketId}: EntryPointId={b.EntryPointId}, Count={b.Count}");

                    _buckets.Add(bucket);
                }

                if(_buckets.Count>0)
                {
#if DBREEZE_VECTOR_CYCLES
                    initialBucketId = _buckets[_buckets.Count - 1].BucketId;
#else
                    initialBucketId = _buckets.Count - 1;
#endif
                    //System.Diagnostics.Debug.WriteLine($"[DBREEZE:] LoadBuckets - Loaded {_buckets.Count} buckets from DB. initialBucketId={initialBucketId}");
                }
                else
                {
                    //System.Diagnostics.Debug.WriteLine($"[DBREEZE:] LoadBuckets - No buckets in DB. Creating {_composer.InstanceManager.InstanceQuantity} new buckets");
                    for (int inst = 0; inst < _composer.InstanceManager.InstanceQuantity; inst++)
                    {
                        NewBucket();
                    }
                }

                _sync.ExitWriteLock();
            }

            Bucket NewBucket()
            {//must be called inside the lock

#if DBREEZE_VECTOR_CYCLES
                // The upper end of the persisted metadata range is exclusive.
                if (initialBucketId >= int.MaxValue - 1)
                    throw new InvalidOperationException("No more HNSW bucket IDs available.");
#endif
                ++initialBucketId;
                var bucket = new Bucket()
                {
                    BucketId = initialBucketId,
                };

                bucket.Graph = new Graph(_composer, bucket, -1);

                _buckets.Add(bucket);

                return bucket;
            }

            public void Flush()
            {
                foreach (var b in _buckets)
                {
                    //Flushing bucket nodes
                    b.Graph.Flush();
                    if(b.Graph.Changed)
                    {  
                        //Flushing bucket info
                        this._composer._parameters.Storage.FlushBucket(b);
#if DBREEZE_VECTOR_CYCLES
                        b.Graph.Changed = false;
#endif
                    }

                }

                //Clearing Items (vectors) cache
                this._composer._parameters.Storage.ClearItemsCache();
            }

#if DBREEZE_VECTOR_CYCLES
            // The composer's read lock excludes AddItems and RemoveItems.
            // A linear sum also works for sparse bucket IDs without allocating
            // a work queue, per-count locks or parallel workers.
            internal long Count(bool onlyDeleted)
            {
                long count = 0;
                foreach (var bucket in _buckets)
                {
                    if (bucket.Count <= 0) continue;
                    count += onlyDeleted ? bucket.DeletedCount : (long)bucket.Count - bucket.DeletedCount;
                }
                return count;
            }

            // Width is implicit in the coordinates. Resolve it once, before
            // replacing any ID, without adding metadata to existing files.
            private int _dimension;

            internal void CheckDimension(int dimension)
            {
                if (_dimension == 0)
                {
                    foreach (var bucket in _buckets)
                    {
                        if (bucket.Count == 0) continue;
                        if (!(bucket.Graph.entryPoint.Item is Array coordinates) || coordinates.Length == 0)
                            throw new InvalidDataException("Missing HNSW entry point coordinates.");
                        _dimension = coordinates.Length;
                        break;
                    }
                    if (_dimension == 0) _dimension = dimension;
                }
                if (_dimension != dimension)
                    throw new ArgumentException("Vector dimension differs from the index.", "vectors");
            }
#endif

            public HashSet<int> GetSearchBucketIDs()
            {
                HashSet<int> ret;
                _sync.EnterReadLock();
                ret = _buckets.Where(r=>r.Count > 0).Select(r => r.BucketId).ToHashSet();
                _sync.ExitReadLock();
                return ret;
            }

#if DBREEZE_VECTOR_CYCLES
            // Caller holds the bucket lock. Legacy files can skip unused buckets.
            // Metadata is loaded in key order and new IDs are appended in that order.
            private Bucket FindBucket(int bucketId)
            {
                if ((uint)bucketId < (uint)_buckets.Count && _buckets[bucketId].BucketId == bucketId)
                    return _buckets[bucketId];

                int lo = 0, hi = _buckets.Count - 1;
                while (lo <= hi)
                {
                    int mid = lo + ((hi - lo) >> 1);
                    var bucket = _buckets[mid];
                    if (bucket.BucketId == bucketId) return bucket;
                    if (bucket.BucketId < bucketId) lo = mid + 1;
                    else hi = mid - 1;
                }
                throw new InvalidDataException(
                    $"HNSW table '{_composer._parameters.Storage.TableName}': missing bucket {bucketId}.");
            }
#endif

            public Bucket GetSearchBucket(int bucketId)
            {
#if DBREEZE_VECTOR_CYCLES
                _sync.EnterReadLock();
                try
                {
                    return FindBucket(bucketId);
                }
                finally
                {
                    _sync.ExitReadLock();
                }
#else
                Bucket bucket;
                _sync.EnterReadLock();
                bucket = _buckets[bucketId];
                _sync.ExitReadLock();

                return bucket;
#endif
            }

          

            Bucket GetFreeInsertBucketOrCreate()
            {//must be called inside the lock

                foreach(var b in _buckets)
                {
                    if (b.InInsertUse || b.Count >= this._composer.MaxItemsInBucket)
                        continue;
                    return b;
                }
                return NewBucket();               
            }

            public Bucket GetInsertBucket(int currentBucketId)
            {
#if DBREEZE_VECTOR_CYCLES
                _sync.EnterWriteLock();
                try
                {
                    var current = currentBucketId == -1 ? null : FindBucket(currentBucketId);
                    if (current != null && current.Count < _composer.MaxItemsInBucket)
                        return current;
                    var next = GetFreeInsertBucketOrCreate();
                    next.InInsertUse = true;
                    if (current != null) current.InInsertUse = false;
                    return next;
                }
                finally
                {
                    _sync.ExitWriteLock();
                }
#else
                //Finding appropriate bucket
                if(currentBucketId == -1)
                {
                    _sync.EnterWriteLock();
                    var newBucket = GetFreeInsertBucketOrCreate();
                    newBucket.InInsertUse = true;
                    _sync.ExitWriteLock();
                    return newBucket;
                }
                else
                {
                    //check existing bucket count
                    _sync.EnterWriteLock();
                    var existingBucket = _buckets[currentBucketId];
                    if (_buckets[currentBucketId].Count >= this._composer.MaxItemsInBucket)
                    {
                        var newBucket = GetFreeInsertBucketOrCreate();
                        newBucket.InInsertUse= true;
                        existingBucket.InInsertUse = false;
                        _sync.ExitWriteLock();
                        return newBucket;
                    }
                    _sync.ExitWriteLock();
                    return existingBucket;
                }
#endif
            }



        }//eoc BucketManager


    }//eoc SmallWorld

}//eon
#endif
