/*
  Copyright https://github.com/wlou/HNSW.Net MIT License
  Copyright (C) 2012 dbreeze.tiesky.com / Oleksiy Solovyov / Ivars Sudmalis.
  It's a free software for those who think that it should be free.
*/

#if NET6FUNC || NET472
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using static DBreeze.Transactions.Transaction;

namespace DBreeze.HNSW
{
    
    internal class VectorTran 
    {

        Dictionary<string, SmallWorld<float[], float>.Composer> dF = new Dictionary<string, SmallWorld<float[], float>.Composer>();
        Dictionary<string, SmallWorld<double[], double>.Composer> dD = new Dictionary<string, SmallWorld<double[], double>.Composer>();

        Transactions.Transaction tran;

        public VectorTran(Transactions.Transaction tran)
        {
            this.tran = tran;
        }

#if DBREEZE_VECTOR_CYCLES
        // A failed graph mutation may have written part of a batch to the
        // transaction. Only a rollback may discard this state.
        internal bool RequiresRollback;
        internal object LastSearch;

        // The two coordinate views can share a metadata owner. Retire both
        // without losing dirty graphs for other tables in the transaction.
        internal void ForgetTable(string name)
        {
            LastSearch = null;
            dF.Remove(name);
            dD.Remove(name);
        }

        internal bool IsCurrent(string name, SmallWorld<float[], float>.Composer graph) =>
            dF.TryGetValue(name, out var current) && ReferenceEquals(graph, current);

        internal bool IsCurrent(string name, SmallWorld<double[], double>.Composer graph) =>
            dD.TryGetValue(name, out var current) && ReferenceEquals(graph, current);

        internal enum Access { Metadata, Coordinates, Insert, Search }

        private static void CheckCapacity(int size)
        {
            if (size <= 0)
                throw new ArgumentOutOfRangeException("BucketSize", size, "Bucket size must be positive for insertion.");
        }

        internal void EnsureUsable()
        {
            if (RequiresRollback)
                throw new InvalidOperationException("Incomplete vector update. Roll back the transaction before continuing.");
        }
#endif

        public void BeforeComit()
        {
#if DBREEZE_VECTOR_CYCLES
            EnsureUsable();
            LastSearch = null;
            RequiresRollback = true;
#endif
            foreach (var el in dF)
                el.Value.Flush();
            foreach (var el in dD)
                el.Value.Flush();
#if DBREEZE_VECTOR_CYCLES
            RequiresRollback = false;
#endif
        }

        public SmallWorld<float[], float>.Composer InitForTableF<TVector>(string tableName, VectorTableParameters<float[]> vectorTableParameters = null
#if DBREEZE_VECTOR_CYCLES
            , Access access = Access.Coordinates
#endif
            )
        {//executed from the lock
#if DBREEZE_VECTOR_CYCLES
            if (access != Access.Search) LastSearch = null;
            bool bound = dF.TryGetValue(tableName, out var graph);
            if (access == Access.Insert && (bound || vectorTableParameters != null))
                CheckCapacity(bound ? graph.MaxItemsInBucket : vectorTableParameters.BucketSize);
            if (!bound)
#else
            if (!dF.TryGetValue(tableName, out var graph))
#endif
            {
                SmallWorld<float[], float>.SmallWorldStorageF storage = new SmallWorld<float[], float>.SmallWorldStorageF();
                storage.tran = this.tran;
                storage.TableName = tableName;

#if DBREEZE_VECTOR_CYCLES
                TurboQuantParams quant = null;
                if (vectorTableParameters != null && vectorTableParameters.GetItem == null)
                {
                    var requested = vectorTableParameters.TurboQuant
                        ?? throw new ArgumentNullException(nameof(vectorTableParameters.TurboQuant));
                    if (requested.IsEnabled)
                    {
                        if (access != Access.Metadata)
                            storage.SetTurboQuantParams(requested);
                        quant = requested;
                    }
                    else
                    {
                        // A plain writer may need to read existing quantized nodes.
                        // Preserve the supplied seed without enabling quantized writes.
                        storage.SetTurboQuantParams(requested);
                    }
                }
#endif
                var parameters = new SmallWorld<float[], float>.Parameters();
                parameters.M = 15;
                parameters.LevelLambda = 1 / Math.Log(parameters.M);

#if DBREEZE_VECTOR_CYCLES
                // Composer constructs both initial and persisted graphs with this node factory.
                if (vectorTableParameters?.NeighbourSelection ==
                    VectorTableParameters<float[]>.eNeighbourSelectionHeuristic.NeighbourSelectionHeuristic)
                    parameters.NeighbourHeuristic = SmallWorld<float[], float>.NeighbourSelectionHeuristic.SelectHeuristic;
#else
                parameters.NeighbourHeuristic = SmallWorld<float[], float>.NeighbourSelectionHeuristic.SelectSimple;
#endif
                parameters.Storage = storage;

                graph = new SmallWorld<float[], float>.Composer(parameters,
                    instanceQuantity: vectorTableParameters?.QuantityOfLogicalProcessorToCompute ?? 0,
#if DBREEZE_VECTOR_CYCLES
                    metadataOwner: dD.GetValueOrDefault(tableName),
#endif
                    GetVectorbyExternalId: vectorTableParameters?.GetItem ?? null);

                if (vectorTableParameters != null)
                {
                    graph.MaxItemsInBucket = vectorTableParameters.BucketSize;
#if !DBREEZE_VECTOR_CYCLES
                    switch (vectorTableParameters.NeighbourSelection)
                    {
                        case VectorTableParameters<float[]>.eNeighbourSelectionHeuristic.NeighbourSelectSimple:
                            graph._parameters.NeighbourHeuristic = SmallWorld<float[], float>.NeighbourSelectionHeuristic.SelectSimple;
                            break;
                        case VectorTableParameters<float[]>.eNeighbourSelectionHeuristic.NeighbourSelectionHeuristic:
                            graph._parameters.NeighbourHeuristic = SmallWorld<float[], float>.NeighbourSelectionHeuristic.SelectHeuristic;
                            break;
                    }
#endif

#if DBREEZE_VECTOR_CYCLES
                    graph.TurboQuantParams = quant;
#else
                    // Pass TurboQuant configuration to storage
                    if (vectorTableParameters.TurboQuant.IsEnabled)
                    {
                        graph.TurboQuantParams = vectorTableParameters.TurboQuant;
                        storage.SetTurboQuantParams(vectorTableParameters.TurboQuant);
                    }
#endif
                }



                dF[tableName] = graph;
            }
#if DBREEZE_VECTOR_CYCLES
            else if (access != Access.Metadata && graph.TurboQuantParams != null)
            {
                // The first enabled object remains bound. Refresh before the next operation.
                graph._parameters.Storage.SetTurboQuantParams(graph.TurboQuantParams);
            }
#endif


            return graph;
        }

        // Bind the double-precision graph for the current transaction cycle.
        public SmallWorld<double[], double>.Composer InitForTableD<TVector>(string tableName, VectorTableParameters<double[]> vectorTableParameters = null
#if DBREEZE_VECTOR_CYCLES
            , Access access = Access.Coordinates
#endif
            )
        {//executed from the lock

#if DBREEZE_VECTOR_CYCLES
            if (access != Access.Search) LastSearch = null;
            bool bound = dD.TryGetValue(tableName, out var graph);
            if (access == Access.Insert && (bound || vectorTableParameters != null))
                CheckCapacity(bound ? graph.MaxItemsInBucket : vectorTableParameters.BucketSize);
            if (!bound)
#else
            if (!dD.TryGetValue(tableName, out var graph))
#endif
            {
                SmallWorld<double[], double>.SmallWorldStorageD storage = new SmallWorld<double[], double>.SmallWorldStorageD();
                storage.tran = this.tran;
                storage.TableName = tableName;

                var parameters = new SmallWorld<double[], double>.Parameters();
                parameters.M = 15;
                parameters.LevelLambda = 1 / Math.Log(parameters.M);
#if DBREEZE_VECTOR_CYCLES
                // Composer constructs both initial and persisted graphs with this node factory.
                if (vectorTableParameters?.NeighbourSelection ==
                    VectorTableParameters<double[]>.eNeighbourSelectionHeuristic.NeighbourSelectionHeuristic)
                    parameters.NeighbourHeuristic = SmallWorld<double[], double>.NeighbourSelectionHeuristic.SelectHeuristic;
#else
                parameters.NeighbourHeuristic = SmallWorld<double[], double>.NeighbourSelectionHeuristic.SelectSimple;
#endif

                parameters.Storage = storage;

                graph = new SmallWorld<double[], double>.Composer(parameters,
                    instanceQuantity: vectorTableParameters?.QuantityOfLogicalProcessorToCompute ?? 0,
#if DBREEZE_VECTOR_CYCLES
                    metadataOwner: dF.GetValueOrDefault(tableName),
#endif
                    GetVectorbyExternalId: vectorTableParameters?.GetItem ?? null);

                if (vectorTableParameters != null)
                {
                    graph.MaxItemsInBucket = vectorTableParameters.BucketSize;
#if !DBREEZE_VECTOR_CYCLES
                    switch (vectorTableParameters.NeighbourSelection)
                    {
                        case VectorTableParameters<double[]>.eNeighbourSelectionHeuristic.NeighbourSelectSimple:
                            graph._parameters.NeighbourHeuristic = SmallWorld<double[], double>.NeighbourSelectionHeuristic.SelectSimple;
                            break;
                        case VectorTableParameters<double[]>.eNeighbourSelectionHeuristic.NeighbourSelectionHeuristic:
                            graph._parameters.NeighbourHeuristic = SmallWorld<double[], double>.NeighbourSelectionHeuristic.SelectHeuristic;
                            break;
                    }
#endif
                }

                



                dD[tableName] = graph;
            }


            return graph;
        }
    }
}
#endif
