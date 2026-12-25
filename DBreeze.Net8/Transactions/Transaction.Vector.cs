/* 
  Copyright (C) 2012 dbreeze.tiesky.com / Oleksiy Solovyov / Ivars Sudmalis.
  It's a free software for those who think that it should be free.
*/
#if NET6FUNC || NET472

using DBreeze.Utils;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DBreeze.HNSW;
using System.Threading;


namespace DBreeze.Transactions
{
    public partial class Transaction : IDisposable
    {
        VectorTran _vectorTransactionHandler;
        object _sync_vectorTransactionHandler;

        private object VectorTransactionSync
        {
            get
            {
                object sync = Volatile.Read(ref _sync_vectorTransactionHandler);
                if (sync != null)
                    return sync;
                object candidate = new object();
                return Interlocked.CompareExchange(ref _sync_vectorTransactionHandler, candidate, null) ?? candidate;
            }
        }

        // A single, transaction-local reader can reuse decoded data only
        // across successive searches on the same committed table version.
        internal SmallWorld<TItem, TDistance>.GraphWalk BeginVectorSearch<TItem, TDistance>(
            string name, SmallWorld<TItem, TDistance>.Graph graph, int k)
            where TDistance : IComparable<TDistance>
        {
            _transactionUnit.EnsureActive();
            var session = _vectorTransactionHandler;
            if (ReadVisibilityScopeModifier_DirtyRead || ReadVisibilityScopeModifier_GenerateNewTableForRead ||
                graph.Count is < 64 or > 65536 || k > 1024 || graph._bucket.DeletedCount != 0 ||
                transactionWriteTables.ContainsKey(name) || IsTableReservedForWrite(name) ||
                !transactionReadTables.TryGetValue(name, out var read) ||
                !read.Ltrie.CanUseCommittedPointLookup || !read.Ltrie.IsCurrentReadVersion(read.dtTableFixed))
            {
                session.LastSearch = null;
                return null;
            }

            var walk = session.LastSearch as SmallWorld<TItem, TDistance>.GraphWalk;
            if (walk == null || !walk.Matches(graph, read.dtTableFixed))
            {
                // A single search should not allocate an index for a whole bucket.
                session.LastSearch = new SmallWorld<TItem, TDistance>.GraphWalk(graph, read.dtTableFixed);
                return null;
            }
            walk.PrepareReader();
            return walk;
        }

        // A graph worker belongs to this synchronous vector operation. Public
        // Select on that thread would deliberately use a committed snapshot.
        // The writer's trie cursor is mutable: copy the value under the same
        // gate for every worker, including the owner. Decode outside the gate.
        internal byte[] ReadVectorValue(string tableName, byte[] key)
        {
            if (transactionWriteTables.TryGetValue(tableName, out var table) && table.TableIsModified)
            {
                lock (VectorTransactionSync)
                {
                    _transactionUnit.EnsureActive();
                    var row = table.GetKey(ref key, null, false);
                    return row.Exists ? row.Value : null;
                }
            }

            // Vector decoding always needs the whole payload now. Follow the
            // same read visibility and clean-writer path as Select, eagerly.
            var source = GetReadTableFromBuffer(tableName, out var root, false,
                pointLookup: true, out bool writerPoint);
            if (source == null) return null;
            var value = writerPoint
                ? source.GetWriterKeyFromReadRoot(key, (DBreeze.LianaTrie.LTrieRootNode)root, false)
                : source.GetKey(ref key, root, false);
            return value.Exists ? value.Value : null;
        }

        /// <summary>
        /// Setup vector layer bound to a table
        /// </summary>
        /// <typeparam name="TVector">Can be float[] or double[], Please note that it is preferable to use float[] for the vector database - precision is acceptable.</typeparam>
        public class VectorTableParameters<TVector>             
        {
            /// <summary>
            /// <para>Can be used when vectors self are already stored somewhere and the vector engine is used only for the indexing.</para>
            /// <para>Otherwise vectors will also be stored in the table.</para>
            /// </summary>
            public Func<long, TVector> GetItem=null;            
            /// <summary>
            /// <para>Default is 0 - automatic, will take about 70% of available CPU's to compute buckets with HNSW graphs in parallel.</para>
            /// <para>Maximal can be used Environment.ProcessorCount</para>
            /// </summary>
            public int QuantityOfLogicalProcessorToCompute = 0;

            /// <summary>
            /// <para>Positive threshold for assigning insert batches. A batch can exceed it. Reads use stored buckets regardless of the threshold.</para>
            /// <para>Each bucket is computed in parallel by CPU processors mentioned in QuantityOfLogicalProcessorToCompute</para>
            /// <para>Buckets are created automatically.</para>
            /// <para>Default is 100000</para>
            /// </summary>
            public int BucketSize = 100000;

            /// <summary>
            /// Default is NeighbourSelectSimple, part of HNSW algorithm (unsafe - can't be changed after the first isnert - take care)
            /// </summary>
            public eNeighbourSelectionHeuristic NeighbourSelection = eNeighbourSelectionHeuristic.NeighbourSelectSimple;

            /// <summary>
            /// 
            /// </summary>
            public enum eNeighbourSelectionHeuristic
            {
                NeighbourSelectSimple,
                NeighbourSelectionHeuristic
            }            
            //automatically - clearDistanceCache: true

            /// <summary>
            /// <para>TurboQuant quantization configuration.</para>
            /// <para>Local float vectors only. Mode.None (default) or non-positive BitWidth disables quantization.</para>
            /// <para>Supported BitWidth is 1..8 for MSE and 1..9 for InnerProduct (including the sign bit).</para>
            /// <para>Mode.MSE: Optimized for minimizing L2 reconstruction error. Use for general compression.</para>
            /// <para>Mode.InnerProduct: Unbiased inner product estimation via two-stage MSE+QJL. Use for KNN search.</para>
            /// </summary>
            public TurboQuantParams TurboQuant = new TurboQuantParams();
        }

        //private object InitGraph<TVector>(string tableName,VectorTableParameters<TVector> vectorTableParameters)
        //{
        //    if (typeof(TVector) == typeof(float[]))
        //        return InitVectorTranF<float[]>(tableName, (VectorTableParameters<float[]>)(object)vectorTableParameters);

        //    if (typeof(TVector) == typeof(double[]))
        //        return InitVectorTranD<double[]>(tableName, (VectorTableParameters<double[]>)(object)vectorTableParameters);

        //    throw new NotSupportedException(
        //        $"DBreeze.Vectorlayer: Type {typeof(TVector)} is not supported.");
        //}

        /// <summary>
        /// 
        /// </summary>
        /// <typeparam name="TVector"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="vectorTableParameters"></param>
        /// <param name="access">Identifies the settings needed for this operation.</param>
        private SmallWorld<float[], float>.Composer InitVectorTranF<TVector>(string tableName, VectorTableParameters<float[]> vectorTableParameters = null,
            VectorTran.Access access = VectorTran.Access.Coordinates)
        {
            EnsureTransactionOwner();
            SmallWorld<float[], float>.Composer graph;
            _vectorTransactionHandler?.EnsureUsable();
            lock (VectorTransactionSync)
            {
                try
                {
                    if (_vectorTransactionHandler == null)
                        _vectorTransactionHandler = new VectorTran(this);
                    graph = _vectorTransactionHandler.InitForTableF<float[]>(tableName, vectorTableParameters, access);
                }
                catch (Exception ex) when (ex is not ArgumentException
                    { ParamName: "BucketSize" or "TurboQuant" or "TurboQuant.Mode" or "TurboQuant.BitWidth" })
                {
                    throw new Exception($"DBreeze. VectorLayer: Init of the table {tableName} has failed.", ex);
                }
            }

            if (access != VectorTran.Access.Metadata)
                graph.ActivateCoordinates();
            return graph;
        }

        /// <summary>
        /// 
        /// </summary>
        /// <typeparam name="TVector"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="vectorTableParameters"></param>
        /// <param name="access">Identifies the settings needed for this operation.</param>
        private SmallWorld<double[], double>.Composer InitVectorTranD<TVector>(string tableName, VectorTableParameters<double[]> vectorTableParameters = null,
            VectorTran.Access access = VectorTran.Access.Coordinates)
        {
            EnsureTransactionOwner();
            SmallWorld<double[], double>.Composer graph;
            _vectorTransactionHandler?.EnsureUsable();
            lock (VectorTransactionSync)
            {
                try
                {
                    if (_vectorTransactionHandler == null)
                        _vectorTransactionHandler = new VectorTran(this);
                    graph = _vectorTransactionHandler.InitForTableD<double[]>(tableName, vectorTableParameters, access);
                }
                catch (Exception ex) when (ex is not ArgumentException
                    { ParamName: "BucketSize" or "TurboQuant" or "TurboQuant.Mode" or "TurboQuant.BitWidth" })
                {
                    throw new Exception($"DBreeze. VectorLayer: Init of the table {tableName} has failed.", ex);
                }
            }
           
            if (access != VectorTran.Access.Metadata)
                graph.ActivateCoordinates();
            return graph;
        }

        /// <summary>
        /// 
        /// </summary>
        /// <typeparam name="TVector">Can be float[] or double[], Please note that it is preferable to use float[] for the vector database - precision is acceptable.</typeparam>
        /// <param name="tableName"></param>
        /// <param name="vectorTableParameters"></param>
        /// <returns></returns>
        /// <exception cref="NotSupportedException"></exception>
        /// <remarks>Both supported array types count the same nodes in this table.</remarks>
        public long VectorsCount<TVector>(string tableName, VectorTableParameters<TVector> vectorTableParameters = null, bool onlyDeletedCount=false)
        {
            if (typeof(TVector) == typeof(float[]))
            {
                var parameters = (VectorTableParameters<float[]>)(object)vectorTableParameters;
                var graph = InitVectorTranF<float[]>(tableName, parameters, VectorTran.Access.Metadata);
                return graph.Metadata.Count(onlyDeletedCount);
            }
            else if (typeof(TVector) == typeof(double[]))
            {
                var parameters = (VectorTableParameters<double[]>)(object)vectorTableParameters;
                var graph = InitVectorTranD<double[]>(tableName, parameters, VectorTran.Access.Metadata);
                return graph.Metadata.Count(onlyDeletedCount);
            }

            throw new NotSupportedException($"DBreeze.Vectorlayer.VectorsCount: Type {typeof(TVector)} is not supported.");
        }

        /// <summary>
        /// 
        /// </summary>
        /// <typeparam name="TVector">Can be float[] or double[], Please note that it is preferable to use float[] for the vector database - precision is acceptable.</typeparam>
        /// <param name="tableName"></param>
        /// <param name="externalIds"></param>
        /// <param name="vectorTableParameters"></param>
        /// <param name="ignoreDeleted"></param>
        /// <returns></returns>
        /// <exception cref="NotSupportedException"></exception>
        public IEnumerable<(long, TVector)> VectorsGetByExternalId<TVector>(string tableName, List<long> externalIds, VectorTableParameters<TVector> vectorTableParameters = null, bool ignoreDeleted = true)
        {
            if (typeof(TVector) == typeof(float[]))
            {
                var parameters = (VectorTableParameters<float[]>)(object)vectorTableParameters;
                var graph = InitVectorTranF<float[]>(tableName, parameters);             
                foreach (var item in graph.GetItems(externalIds, ignoreDeleted: ignoreDeleted))
                    yield return (item.externalId, (TVector)(object)item.item);
            }
            else if (typeof(TVector) == typeof(double[]))
            {
                var parameters = (VectorTableParameters<double[]>)(object)vectorTableParameters;
                var graph = InitVectorTranD<double[]>(tableName, parameters);
                foreach (var item in graph.GetItems(externalIds, ignoreDeleted: ignoreDeleted))
                    yield return (item.externalId, (TVector)(object)item.item);
            }
            else
                throw new NotSupportedException($"DBreeze.Vectorlayer.VectorsGetByExternalId: Type {typeof(TVector)} is not supported.");
        }

        /// <summary>
        /// Gets all vectors from storage, useful for graph compaction and batch processing.
        /// </summary>
        /// <typeparam name="TVector">Can be float[] or double[], Please note that it is preferable to use float[] for the vector database - precision is acceptable.</typeparam>
        /// <param name="tableName">Table name where vectors are stored</param>        
        /// <param name="vectorTableParameters">Optional vector table configuration parameters</param>
        /// <param name="ignoreDeleted">If true (default), only returns non-soft-deleted vectors</param>
        /// <returns>Stored external identifiers and their vectors.</returns>
        /// <exception cref="NotSupportedException"></exception>
        public IEnumerable<(long, TVector)> VectorsGetAll<TVector>(string tableName, VectorTableParameters<TVector> vectorTableParameters = null, 
            bool ignoreDeleted = true)
        {            

            if (typeof(TVector) == typeof(float[]))
            {
                var parameters = (VectorTableParameters<float[]>)(object)vectorTableParameters;
                var graph = InitVectorTranF<float[]>(tableName, parameters);
                
                foreach (var item in graph.GetAllItems(ignoreDeleted: ignoreDeleted))
                    yield return (item.externalId, (TVector)(object)item.item);

            }
            else if (typeof(TVector) == typeof(double[]))
            {
                var parameters = (VectorTableParameters<double[]>)(object)vectorTableParameters;
                var graph = InitVectorTranD<double[]>(tableName, parameters);

                foreach (var item in graph.GetAllItems(ignoreDeleted: ignoreDeleted))
                    yield return (item.externalId, (TVector)(object)item.item);
            }
            else
                throw new NotSupportedException($"DBreeze.Vectorlayer.VectorsGetAll: Type {typeof(TVector)} is not supported.");
        }


        // A single external ID identifies one current vector, even across
        // partitions. Keep the final occurrence in the caller's order.
        private static IList<(long, T)> LastVectorsById<T>(IList<(long, T)> vectors)
        {
            var seen = new HashSet<long>(vectors.Count);
            List<(long, T)> unique = null;
            for (int i = vectors.Count - 1; i >= 0; i--)
            {
                var point = vectors[i];
                if (seen.Add(point.Item1))
                {
                    unique?.Add(point);
                }
                else if (unique == null)
                {
                    // Only allocate a replacement list after an actual repeat.
                    unique = new List<(long, T)>(vectors.Count - 1);
                    for (int j = vectors.Count - 1; j > i; j--)
                        unique.Add(vectors[j]);
                }
            }
            if (unique == null) return vectors;
            unique.Reverse();
            return unique;
        }

        private void InsertVectors<T>(SmallWorld<T[], T>.Composer graph, IList<(long, T[])> vectors)
            where T : unmanaged, System.Numerics.IFloatingPointIeee754<T>
        {
            if (vectors == null || vectors.Count == 0) return;

            // AddItems removes existing IDs before building each partition.
            // Check the whole request before touching the first ID or array.
            int dimension = 0;
            bool ascending = true, descending = true;
            long previous = 0;
            for (int i = 0; i < vectors.Count; i++)
            {
                var point = vectors[i];
                if (i != 0)
                {
                    ascending &= point.Item1 > previous;
                    descending &= point.Item1 < previous;
                }
                previous = point.Item1;
                var coordinates = point.Item2;
                if (coordinates == null)
                    throw new ArgumentNullException(nameof(vectors), $"Vector at index {i} is null.");
                if (i == 0) dimension = coordinates.Length;
                if (dimension == 0 || coordinates.Length != dimension)
                    throw new ArgumentException($"Inconsistent or empty vector at index {i}.", nameof(vectors));
                if (!CosineDistance.AllFinite(coordinates))
                    throw new ArgumentException($"Non-finite coordinate in vector at index {i}.", nameof(vectors));
            }
            // Strictly ordered IDs are already unique. Validate all arrays
            // before discarding superseded points or normalizing any vector.
            if (!ascending && !descending) vectors = LastVectorsById(vectors);
            graph.BucketManager.CheckDimension(dimension);

            var session = _vectorTransactionHandler;
            session.RequiresRollback = true;
            graph.AddItems(vectors, clearDistanceCache: true);
            session.RequiresRollback = false;
        }

        private void RemoveVectors(IVectorMetadata graph, List<long> externalIds)
        {
            var session = _vectorTransactionHandler;
            session.RequiresRollback = true;
            graph.RemoveItems(externalIds);
            graph.Flush();
            session.RequiresRollback = false;
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="tableName"></param>
        /// <remarks>Within one call, the last vector for each external ID wins. All coordinates must be finite and all inputs must have the same valid dimension.</remarks>
        /// <param name="vectors">(long ExternalId of the Vector, float[] vector itself - will be auto normalized)</param>
        /// <param name="vectorTableParameters"></param>
        /// <remarks>
        /// Builds the HNSW index synchronously inside this transaction. The changes become visible
        /// after the normal transaction commit. TextDeferredIndexer is not used by this API.
        /// </remarks>
        public void VectorsInsert(string tableName, IList<(long, float[])> vectors, VectorTableParameters<float[]> vectorTableParameters = null)
        {
            var graph = InitVectorTranF<float[]>(tableName, vectorTableParameters,
                vectors != null && vectors.Count != 0 ? VectorTran.Access.Insert : VectorTran.Access.Metadata);
            InsertVectors(graph, vectors);

        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="tableName"></param>
        /// <remarks>Within one call, the last vector for each external ID wins. All coordinates must be finite and all inputs must have the same valid dimension.</remarks>
        /// <param name="vectors">(long ExternalId of the Vector, double[] vector itself - will be auto normalized)</param>
        /// <param name="vectorTableParameters"></param>
        /// <remarks>
        /// Builds the HNSW index synchronously inside this transaction. The changes become visible
        /// after the normal transaction commit. TextDeferredIndexer is not used by this API.
        /// </remarks>
        public void VectorsInsert(string tableName, IList<(long, double[])> vectors, VectorTableParameters<double[]> vectorTableParameters = null)
        {
            var graph = InitVectorTranD<double[]>(tableName, vectorTableParameters,
                vectors != null && vectors.Count != 0 ? VectorTran.Access.Insert : VectorTran.Access.Metadata);
            InsertVectors(graph, vectors);
        }


        /// <summary>
        /// Marks vectors as deleted (soft delete). Deleted vectors will not appear in Semantic results (regulated by parameter ignoreDeleted)
        /// </summary>
        /// <typeparam name="TVector"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="externalIds"></param>
        /// <param name="vectorTableParameters"></param>
        /// <exception cref="NotSupportedException"></exception>
        /// <remarks>Soft deletion uses the table's shared metadata and does not load coordinates.</remarks>
        public void VectorsRemove<TVector>(string tableName, List<long> externalIds, VectorTableParameters<TVector> vectorTableParameters = null)
        {
            if (typeof(TVector) == typeof(float[]))
            {
                var parameters = (VectorTableParameters<float[]>)(object)vectorTableParameters;
                var graph = InitVectorTranF<float[]>(tableName, parameters, VectorTran.Access.Metadata);
                RemoveVectors(graph.Metadata, externalIds);
            }
            else if (typeof(TVector) == typeof(double[]))
            {
                var parameters = (VectorTableParameters<double[]>)(object)vectorTableParameters;
                var graph = InitVectorTranD<double[]>(tableName, parameters, VectorTran.Access.Metadata);
                RemoveVectors(graph.Metadata, externalIds);
            }
            else
                throw new NotSupportedException($"DBreeze.Vectorlayer.VectorsCount: Type {typeof(TVector)} is not supported.");
        }

        ///// <summary>
        ///// For float[]. Marks vectors as deleted (soft delete). Deleted vectors will not appear in Semantic results (regulated by parameter ignoreDeleted).
        ///// </summary>
        ///// <param name="tableName"></param>
        ///// <param name="externalIds">List of external IDs to mark as deleted</param>
        ///// <param name="vectorTableParameters"></param>
        //public void VectorsRemoveF(string tableName, List<long> externalIds, VectorTableParameters<float[]> vectorTableParameters = null)
        //{
        //    var graph = InitVectorTranF<float[]>(tableName, vectorTableParameters);
        //    graph.RemoveItems(externalIds);
        //    graph.Flush();
        //}

        ///// <summary>
        ///// For double[]. Marks vectors as deleted (soft delete). Deleted vectors will not appear in search results.
        ///// </summary>
        ///// <param name="tableName"></param>
        ///// <param name="externalIds">List of external IDs to mark as deleted</param>
        ///// <param name="vectorTableParameters"></param>
        //public void VectorsRemoveD(string tableName, List<long> externalIds, VectorTableParameters<double[]> vectorTableParameters = null)
        //{
        //    var graph = InitVectorTranD<double[]>(tableName, vectorTableParameters);
        //    graph.RemoveItems(externalIds);
        //    graph.Flush();
        //}

        /// <summary>
        /// 
        /// </summary>
        /// <param name="tableName"></param>
        /// <param name="queryVector">A nonempty vector of finite coordinates with the same dimension as the index. The query is normalized automatically.</param>
        /// <param name="quantity">finds 'quantity' closest vectors</param>
        /// <param name="vectorTableParameters"></param>
        /// <returns>Returns ExternalIDs of closest vectors to the queryVector and distance between them sorted ascending</returns>
        public IEnumerable<(long externalId, float distance)> VectorsSearchSimilar(string tableName, float[] queryVector, int quantity = 10, VectorTableParameters<float[]> vectorTableParameters = null, bool ignoreDeleted = true) //, HashSet<byte[]> excludingDocuments = null
        {
            ArgumentNullException.ThrowIfNull(queryVector);
            if (queryVector.Length == 0)
                throw new ArgumentException("The query vector cannot be empty.", nameof(queryVector));
            if (!CosineDistance.AllFinite(queryVector))
                throw new ArgumentException("Query coordinates must be finite.", nameof(queryVector));
            var graph = InitVectorTranF<float[]>(tableName, vectorTableParameters, VectorTran.Access.Search);
            var session = _vectorTransactionHandler;
            var r1 = graph.KNNSearch(queryVector, quantity, clearDistanceCache: true, ignoreDeleted: ignoreDeleted);
            try
            {
                foreach (var br in r1)
                    yield return (br.ExternalId, br.Distance);
            }
            finally
            {
                // Disposing an old iterator must not flush an abandoned graph.
                if (session == _vectorTransactionHandler && !session.RequiresRollback && session.IsCurrent(tableName, graph))
                {
                    session.RequiresRollback = true;
                    graph.Flush();
                    session.RequiresRollback = false;
                }
            }
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="tableName"></param>
        /// <param name="queryVector">A nonempty vector of finite coordinates with the same dimension as the index. The query is normalized automatically.</param>
        /// <param name="quantity">finds 'quantity' closest vectors</param>
        /// <param name="vectorTableParameters"></param>
        /// <returns>Returns ExternalIDs of closest vectors to the queryVector and distance between them sorted ascending</returns>        
        public IEnumerable<(long externalId, double distance)> VectorsSearchSimilar(string tableName, double[] queryVector, int quantity = 10, VectorTableParameters<double[]> vectorTableParameters = null, bool ignoreDeleted = true) //, HashSet<byte[]> excludingDocuments = null
        {
            ArgumentNullException.ThrowIfNull(queryVector);
            if (queryVector.Length == 0)
                throw new ArgumentException("The query vector cannot be empty.", nameof(queryVector));
            if (!CosineDistance.AllFinite(queryVector))
                throw new ArgumentException("Query coordinates must be finite.", nameof(queryVector));
            var graph = InitVectorTranD<double[]>(tableName, vectorTableParameters, VectorTran.Access.Search);
            var session = _vectorTransactionHandler;
            var r1 = graph.KNNSearch(queryVector, quantity, clearDistanceCache: true, ignoreDeleted: ignoreDeleted);
            try
            {
                foreach (var br in r1)
                    yield return (br.ExternalId, br.Distance);
            }
            finally
            {
                // Disposing an old iterator must not flush an abandoned graph.
                if (session == _vectorTransactionHandler && !session.RequiresRollback && session.IsCurrent(tableName, graph))
                {
                    session.RequiresRollback = true;
                    graph.Flush();
                    session.RequiresRollback = false;
                }
            }

        }
              


        /// <summary>
        ///// <para>Inserts associated with the external documents vectors into VectorStorage created under tableName.</para>
        ///// <para>It is possible to have many storages, just use different table names</para>
        ///// <para>This operation uses inserts into tableName, so tran.SynchronizeTables must reflect that</para>
        ///// </summary>
        ///// <param name="tableName">Table where VectorEngine stores its data. Supplied table must be used only by the vector engine.</param>
        ///// <param name="vectors">Key is an External Document ID; Value is a vector representing the document.</param>
        ///// <param name="deferredIndexing">not used for now, due to the high speed of inserts</param>
        ///// <returns>list of internalIDs associated with the inserted documents externalIDs (not necessary to store, communication with Vectors via externalID is possible)</returns>
        //public void VectorsInsert(string tableName, IReadOnlyDictionary<byte[], double[]> vectors,bool deferredIndexing = false)
        //{
        //    Vectors world = new Vectors(this, tableName);
        //    world.AddVectors(vectors);
        //}

        ///// <summary>
        ///// Gets vectors by externalDocumentIDs.
        ///// </summary>
        ///// <param name="tableName"></param>
        ///// <param name="externalDocumentIDs"></param>
        ///// <returns></returns>
        //public IEnumerable<(long, double[])> VectorsGetByExternalDocumentIDs(string tableName, List<byte[]> externalDocumentIDs)
        //{
        //    Vectors world = new Vectors(this, tableName);
        //    return world.GetVectorsByExternalId(externalDocumentIDs);


        //}



        ///// <summary>
        ///// <para>Removes External documents from the VectorStorage of tableName.</para>
        ///// <para>Internally Uses tableName.Insert operations, so tran.SynchronizeTables must reflect that.</para>
        ///// <para>Actually VectorStorage will go on to hold those associated vectors, but they will not appear in tran.VectorsSearchSimilar.</para>
        ///// <para>It is possible to restore association with the activate = true parameter</para>
        ///// </summary>
        ///// <param name="tableName"></param>
        ///// <param name="externalDocumentIDs"></param>
        ///// <param name="activate">default is false (to remove/deactivate operation), it is possible again to activate removed association</param>
        //public void VectorsRemove(string tableName, List<byte[]> externalDocumentIDs, bool activate = false)
        //{
        //    Vectors world = new Vectors(this, tableName);
        //    world.RemoveByExternalId(externalDocumentIDs);
        //}


        ///// <summary>
        ///// Having that each clusterPrototypes vector represent a cluster and itemsToBeClustered must be sparsed between clusterPrototypes
        ///// </summary>
        ///// <param name="clusterPrototypes">Each element is a vector representing a cluster (around it must concentrate itemsToBeClustered)</param>
        ///// <param name="itemsToBeClustered">Vectors of all items that we want to assign to clusters</param>
        ///// <returns>Key is a index in clusterPrototypes 0..clusterPrototypes-1; Value: List of indexes in itemsToBeClustered</returns>
        //public Dictionary<int, List<int>> VectorsClusteringKMeans(List<double[]> clusterPrototypes, List<double[]> itemsToBeClustered)
        //{
        //    return DBreeze.VectorLayer.Clustering.KMeansCluster(clusterPrototypes, itemsToBeClustered);        
        //}


        ///// <summary>
        ///// <para>Searches similar documents to vectorRequest in VectorStorage of tableName.</para>        
        ///// <para>This operation only selects from tableName</para>
        ///// </summary>
        ///// <param name="tableName"></param>
        ///// <param name="vectorQuery">query vector, will be searched the most relevant to it in the table</param>
        ///// <param name="maxReturnQuantity">Default is 100, maximal return quantity (if very big - complete table will be returned), also can work VectorsSearchSimilar(.,maxReturnQuantity = 10000,.).Take(5000) or VectorsSearchSimilar(...).Take(10)  </param>
        ///// <param name="excludingDocuments">Default is null, External Documents IDs to be excluded from the search</param>
        ///// <returns>ExternalIds sorted by relevance</returns>
        //public IEnumerable<byte[]> VectorsSearchSimilar(string tableName, double[] vectorQuery, int maxReturnQuantity = 100, HashSet<byte[]> excludingDocuments = null)
        //{
        //    if (maxReturnQuantity < 1)
        //        maxReturnQuantity = 100;

        //    Vectors world = new Vectors(this, tableName);
        //    foreach(var el in world.GetSimilar(vectorQuery, maxReturn: maxReturnQuantity, excludingDocuments))
        //        yield return el.ExternalId;
        //}



        /// <summary>
        /// Legacy compatibility hook for the vector branch of TextDeferredIndexer.
        /// </summary>
        /// <remarks>
        /// This method intentionally performs no HNSW indexing. It is a compatibility placeholder
        /// and must not be used as a production indexing path. Public VectorsInsert overloads build
        /// HNSW synchronously and do not enqueue deferred vector work.
        /// </remarks>
        /// <param name="tableName"></param>
        /// <param name="internalIDs">must be already sorted ascending</param>
        internal void VectorsDoIndexing(string tableName, List<int> internalIDs)
        {
            

        }


    }
}
#else
using System;
using System.Collections.Generic;

namespace DBreeze.Transactions
{
    public partial class Transaction : IDisposable
    {
        /// <summary>
        /// Legacy compatibility hook for the vector branch of TextDeferredIndexer.
        /// </summary>
        /// <remarks>
        /// This method intentionally performs no HNSW indexing. It is a compatibility placeholder
        /// and must not be used as a production indexing path.
        /// </remarks>
        /// <param name="tableName"></param>
        /// <param name="internalIDs">must be already sorted ascending</param>
        internal void VectorsDoIndexing(string tableName, List<int> internalIDs)
        {


        }
    }
}
#endif
