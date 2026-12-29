using System;
using System.Collections.Generic;
using System.IO;
using DBreeze.LianaTrie;
using DBreeze.SchemeInternal;
using DBreeze.Storage;

namespace DBreeze.TextSearch;

internal partial class TextDeferredIndexer
{
    internal const string BM25FileName = "_DBreezeBM25Indexer";
    private LTrie _bm25Queue;
    // The schema checks membership under _pendingText. Only the worker
    // moves the queue head. Writers append under _sync.
    private readonly HashSet<string> _pendingBM25 = new(StringComparer.Ordinal);
    private readonly Queue<string> _bm25Ready = new();
    private readonly HashSet<string> _invalidBM25Names = new(StringComparer.Ordinal);
    private Exception _invalidBM25Row;

    private void OpenBM25Queue()
    {
        var settings = _engine.DBreezeSchema.AuxiliarySettings(BM25FileName, out var mode);
        var storage = new StorageLayer(Path.Combine(_engine.MainFolder, BM25FileName),
            settings, _engine, mode: mode);
        _bm25Queue = new LTrie(storage) { TableName = "DBreeze.BM25Indexer" };
    }

    private void LoadBM25Queue()
    {
        if (!_engine.DBreezeSchema.BM25QueueExists()) return;
        OpenBM25Queue();
        foreach (var row in _bm25Queue.IterateForward(true, false))
        {
            var value = row.GetFullValue(true);
            string name;
            try
            {
                name = DbUserTables.NameEncoding.GetString(row.Key);
                DbUserTables.UserTableNameIsOk(name);
            }
            catch (Exception ex) when (ex is ArgumentException or Exceptions.DBreezeException)
            {
                _invalidBM25Row ??= ex;
                continue;
            }
            if (value is [0]) continue;
            if (value is not [1])
            {
                _invalidBM25Row ??= new InvalidDataException("Invalid BM25 wake-up for table: " + name);
                _invalidBM25Names.Add(name);
                continue;
            }
            _pendingBM25.Add(name);
            _bm25Ready.Enqueue(name);
        }
    }

    // Only the BM25 table owns the document changes. Persist a wake-up first
    // so recovery needs no new participant in the transaction journal.
    internal void ArmBM25(List<string> names)
    {
        lock (_sync)
        {
            ThrowIfNotAcceptingWork();
            if (_bm25Queue == null)
            {
                _engine.DBreezeSchema.RegisterBM25Queue();
                OpenBM25Queue();
            }
            if (_invalidBM25Names.Count != 0 && names.Exists(_invalidBM25Names.Contains))
                throw new InvalidDataException("Invalid BM25 queue record.", _invalidBM25Row);
            bool changed = false;
            foreach (string name in names)
            {
                if (_pendingBM25.Contains(name)) continue;
                _bm25Queue.Add(DbUserTables.NameEncoding.GetBytes(name), [1]);
                changed = true;
            }
            if (changed)
            {
                try { _bm25Queue.Commit(); }
                catch
                {
                    _engine.DBisOperable = false;
                    _engine.DBisOperableReason = "BM25Indexer.Enqueue";
                    throw;
                }
                DurabilityTestHooks.Hit("bm25.queue-prepared");
                lock (_pendingText)
                    foreach (string name in names)
                        if (_pendingBM25.Add(name))
                            _bm25Ready.Enqueue(name);
            }
            StartDefferedIndexing();
        }
    }

    private string NextBM25(HashSet<string> parked)
    {
        lock (_sync)
        {
            for (int i = 0; i < _bm25Ready.Count; i++)
            {
                string name = _bm25Ready.Peek();
                if (parked == null || !parked.Contains(name)) return name;
                _bm25Ready.Enqueue(_bm25Ready.Dequeue());
            }
            return null;
        }
    }

    private void ProcessBM25Batch(string name)
    {
        using var tx = _engine.GetTransaction();
        tx.SynchronizeTables(name);
        if (!_engine.DBreezeSchema.IfUserTableExists(name))
            throw new InvalidDataException("Unbound deferred BM25 table: " + name);
        // Pre-decision rollback can leave a newly created table empty.
        bool more = false;
        if (tx.Count(name) != 0)
        {
            more = tx.ApplyBM25Queue(name);
            tx.Commit();
            DurabilityTestHooks.Hit("bm25.indexed");
        }
        // Keep the table reservation through acknowledgement. A later
        // writer may reuse the marker as soon as the reservation is released.
        lock (_sync)
        {
            if (more)
            {
                _bm25Ready.Enqueue(_bm25Ready.Dequeue());
                return;
            }
            try
            {
                // A fixed-size flag avoids appending rows on every cycle.
                _bm25Queue.Add(DbUserTables.NameEncoding.GetBytes(name), [0]);
                _bm25Queue.Commit();
            }
            catch
            {
                _engine.DBisOperable = false;
                _engine.DBisOperableReason = "BM25Indexer.Acknowledge";
                throw;
            }
            lock (_pendingText) _pendingBM25.Remove(name);
            _bm25Ready.Dequeue();
        }
    }
}
