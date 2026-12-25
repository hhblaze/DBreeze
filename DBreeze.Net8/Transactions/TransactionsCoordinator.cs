/* 
  Copyright (C) 2012 dbreeze.tiesky.com / Alex Solovyov / Ivars Sudmalis.
  It's free software for those who think that it should be free.
*/

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using DBreeze;
using DBreeze.Utils;
using DBreeze.LianaTrie;
using DBreeze.Exceptions;
using DBreeze.SchemeInternal;

namespace DBreeze.Transactions
{
    internal class TransactionsCoordinator
    {
        DbReaderWriterLock _sync_transactions = new DbReaderWriterLock();
        /// <summary>
        /// Active transactions indexed by their original thread id.
        /// </summary>
        Dictionary<int, TransactionUnit> _transactions = new Dictionary<int, TransactionUnit>();

        internal DBreezeEngine _engine = null;

        internal bool HasCurrentTransaction()
        {
            _sync_transactions.EnterReadLock();
            try
            {
                return _transactions.ContainsKey(Environment.CurrentManagedThreadId);
            }
            finally
            {
                _sync_transactions.ExitReadLock();
            }
        }

        public TransactionsCoordinator(DBreezeEngine engine)
        {
            this._engine = engine;            
        }

        /// <summary>
        /// Fast access to the Schema object.
        /// Used by Transaction class
        /// </summary>
        public Scheme GetSchema
        {
            get { return this._engine.DBreezeSchema; }
        }



        /// <summary>
        /// 
        /// </summary>
        /// <param name="transactionType">0 = standard transaction, 1 - locked transaction</param>
        /// <param name="lockType"></param>
        /// <param name="tables"></param>
        /// <returns></returns>
        public Transaction GetTransaction(int transactionType, eTransactionTablesLockTypes lockType, params string[] tables)
        {
            //this check is done on upper level
            //if (!this.DbIsOperatable)
            //    return null;

            //Transaction must have 2 classes one class is for the user, with appropriate methods, second for technical purposes TransactionDetails, where we store different transaction information
            //both classes must be bound into one class TransactionUnit

            if (HasCurrentTransaction())
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.TRANSACTION_NESTED_NOT_ALLOWED);

            // Reject nesting before construction: a locked transaction could wait on its own lock.
            TransactionUnit transactionUnit = new TransactionUnit(transactionType, this, lockType, tables);

            //Adding transaction to the list
            _sync_transactions.EnterWriteLock();
            try
            {
                this._transactions.Add(transactionUnit.TransactionThreadId, transactionUnit);
            }
            catch (System.Exception ex)
            {
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.TRANSACTION_GETTING_TRANSACTION_FAILED, ex);
            }
            finally
            {
                _sync_transactions.ExitWriteLock();
            }

            return transactionUnit.Transaction;
        }

        ///// <summary>
        ///// 
        ///// </summary>
        ///// <returns></returns>
        //public Transaction GetTransaction()
        //{
        //    //this check is done on upper level
        //    //if (!this.DbIsOperatable)
        //    //    return null;

        //    //Transaction must have 2 classes one class is for the user, with appropriate methods, second for technical purposes TransactionDetails, where we store different transaction information
        //    //both classes must be bound into one class TransactionUnit
            
        //    TransactionUnit transactionUnit = new TransactionUnit(this);
           
            

        //    //Checking if the same transaction already exists in the list of Transactions. 
        //    //It could happen in case of abnormal termination of parallel thread, without disposing of the transaction.
        //    //So we delete pending transaction first, then create new one.
        //    bool reRun = false;
        //    _sync_transactions.EnterReadLock();
        //    try
        //    {
        //        if (this._transactions.ContainsKey(transactionUnit.TransactionThreadId))
        //        {
        //            reRun = true;
        //        }
        //    }
        //    finally
        //    {
        //        _sync_transactions.ExitReadLock();
        //    }

        //    if (reRun)
        //    {
        //        UnregisterTransaction(transactionUnit.TransactionThreadId);
        //        return GetTransaction();
        //    }

        //    //Adding transaction to the list
        //    _sync_transactions.EnterWriteLock();
        //    try
        //    {
        //        this._transactions.Add(transactionUnit.TransactionThreadId, transactionUnit);
        //    }
        //    catch (System.Exception ex)
        //    {
        //        throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.TRANSACTION_GETTING_TRANSACTION_FAILED,ex);                
        //    }
        //    finally
        //    {
        //        _sync_transactions.ExitWriteLock();
        //    }

        //    return transactionUnit.Transaction;
        //}

        // The thread id indexes reservations and waiters. It can already name
        // a successor when a previous transaction reaches its finally block.
        public void UnregisterTransaction(TransactionUnit unit)
        {
            int transactionThreadId = unit.TransactionThreadId;
            bool reserved;
            _sync_transactions.EnterWriteLock();
            try
            {
                if (unit.Finishing || !_transactions.TryGetValue(transactionThreadId, out var current) ||
                    !ReferenceEquals(current, unit))
                    return;

                // Only writers must remain visible to the conflict scan during cleanup.
                reserved = unit.TransactionWriteTablesCount != 0;
                unit.Finishing = true;
                if (!reserved)
                    _transactions.Remove(transactionThreadId);
            }
            finally
            {
                _sync_transactions.ExitWriteLock();
            }

            bool finished = false;
            try
            {
                // TransactionIsFinished may roll back the shared trie. Do not hold a
                // coordinator lock during I/O or let another writer enter that trie.
                unit.Dispose();
                finished = true;
            }
            finally
            {
                if (reserved)
                {
                    _sync_transactions.EnterWriteLock();
                    try
                    {
                        _transactions.Remove(transactionThreadId);
                    }
                    finally
                    {
                        _sync_transactions.ExitWriteLock();
                    }
                }
                SignalWriteWaiters(transactionThreadId);

                // Registration can end on rejection, before the application disposes
                // its transaction. The thread's explicit session has a longer lifetime.
                try { unit.Transaction.ReleaseOpenTables(); }
                catch when (!finished) { /* Preserve the original rollback error. */ }
            }
        }

        /// <summary>
        /// Is called by the engine on Dispose.
        /// </summary>
        public void UnregisterAllTransactions()
        {
            Exception exc = null;
            List<TransactionUnit> transactionUnits;

            _sync_transactions.EnterWriteLock();
            try
            {
                transactionUnits = _transactions.Values.Where(unit => !unit.Finishing).ToList();
                foreach (TransactionUnit unit in transactionUnits)
                    unit.Finishing = true;
                this._transactions.Clear();
            }
            finally
            {
                _sync_transactions.ExitWriteLock();
            }

            foreach (TransactionUnit transactionUnit in transactionUnits)
            {
                try
                {
                    transactionUnit.Dispose();
                }
                catch (Exception ex)
                {
                    if (exc == null)
                        exc = ex;
                }
            }

            SignalWriteWaiters(Int32.MinValue);
        }



        #region "Registering Tables for Writing or Read-Commited before making operations, for avoiding deadLocks"

        object _sync_dl = new object();

        sealed class WriteReservationWaiter
        {
            internal readonly int TransactionThreadId;
            internal readonly List<string> Tables;
            // Keep the spin short: the owner normally needs to finish a transaction before signaling.
            internal readonly System.Threading.ManualResetEventSlim Gate = new(false, spinCount: 8);
            internal readonly List<int> Blockers;

            internal WriteReservationWaiter(int transactionThreadId, List<string> tables, List<int> blockers)
            {
                TransactionThreadId = transactionThreadId;
                Tables = new List<string>(tables);
                Blockers = blockers;
            }
        }

        readonly Dictionary<int, WriteReservationWaiter> _writeWaiters = new Dictionary<int, WriteReservationWaiter>();
        readonly List<int> _writeWaiterSequence = new List<int>();

        void RemoveWriteWaiterUnderLock(int transactionThreadId)
        {
            _writeWaiters.Remove(transactionThreadId);
            _writeWaiterSequence.Remove(transactionThreadId);
        }

        void SignalWriteWaiters(int removedTransactionThreadId)
        {
            lock (_sync_dl)
            {
                if (removedTransactionThreadId == Int32.MinValue)
                {
                    foreach (WriteReservationWaiter waiter in _writeWaiters.Values)
                        waiter.Gate.Set();
                    return;
                }

                WriteReservationWaiter removedWaiter;
                if (_writeWaiters.TryGetValue(removedTransactionThreadId, out removedWaiter))
                {
                    RemoveWriteWaiterUnderLock(removedTransactionThreadId);
                    removedWaiter.Gate.Set();
                }

                foreach (WriteReservationWaiter waiter in _writeWaiters.Values)
                {
                    if (waiter.Blockers.Remove(removedTransactionThreadId) && waiter.Blockers.Count == 0)
                        waiter.Gate.Set();
                }
            }
        }

        bool WaitPathExists(int fromTransactionThreadId, int targetTransactionThreadId, HashSet<int> visited)
        {
            Stack<int> pending = new Stack<int>();
            pending.Push(fromTransactionThreadId);
            while (pending.Count > 0)
            {
                int current = pending.Pop();
                if (current == targetTransactionThreadId)
                    return true;
                if (!visited.Add(current))
                    continue;

                WriteReservationWaiter waiter;
                if (!_writeWaiters.TryGetValue(current, out waiter))
                    continue;
                foreach (int blocker in waiter.Blockers)
                    pending.Push(blocker);
            }
            return false;
        }

        /// <summary>
        /// Access synchronizer.
        /// All calls of the WRITE LOCATOR come over this function.
        /// </summary>
        /// <param name="owner">The requesting transaction registration.</param>
        /// <param name="tablesNames"></param>
        public void RegisterWriteTablesForTransaction(TransactionUnit owner, List<string> tablesNames,bool calledBySynchronizer)
        {
            int transactionThreadId = owner.TransactionThreadId;
            WriteReservationWaiter waiter = null;
            bool terminatingForDeadlock = false;

            try
            {
                while (true)
                {
                    TransactionUnit transactionUnit = null;
                    bool deadlock = false;
                    bool transactionMissing = false;
                    bool reservationGranted = false;

                    lock (_sync_dl)
                    {
                        if (waiter != null)
                            waiter.Gate.Reset();

                        _sync_transactions.EnterReadLock();
                        try
                        {
                            this._transactions.TryGetValue(transactionThreadId, out transactionUnit);
                            if (transactionUnit != owner || owner.Finishing)
                            {
                                transactionMissing = true;
                            }
                            else
                            {
                                if (waiter == null)
                                {
                                    bool requiresDeadlockDetection = false;
                                    if (!calledBySynchronizer)
                                    {
                                        int transactionWriteTablesCount = transactionUnit.TransactionWriteTablesCount;
                                        if (transactionWriteTablesCount != 0 &&
                                            transactionUnit.IntersectsReservedTables(tablesNames, reservedFirstOnTie: true))
                                            return;

                                        if (_engine.Configuration.NotifyAhead_WhenWriteTablePossibleDeadlock && transactionWriteTablesCount > 0)
                                            throw new Exception("Put table \"" + tablesNames.FirstOrDefault() + "\" into tran.SynchronizeTables statement, because it will be modified");

                                        // A transaction holding no write table cannot close a wait cycle.
                                        // SynchronizeTables also reserves its complete set atomically before any write.
                                        requiresDeadlockDetection = transactionWriteTablesCount > 0;
                                    }

                                    List<int> blockers = null;
                                    foreach (var other in _transactions)
                                    {
                                        if (other.Key != transactionThreadId && other.Value.TransactionWriteTablesCount != 0 &&
                                            other.Value.IntersectsReservedTables(tablesNames, reservedFirstOnTie: false))
                                            (blockers ??= new List<int>()).Add(other.Key);
                                    }

                                    // Later requests must not pass earlier conflicting waiters.
                                    foreach (int queuedId in _writeWaiterSequence)
                                    {
                                        var earlier = _writeWaiters[queuedId];
                                        if (DbUserTables.TableNamesIntersect(tablesNames, earlier.Tables) &&
                                            (blockers == null || !blockers.Contains(queuedId)))
                                            (blockers ??= new List<int>()).Add(queuedId);
                                    }

                                    // Both scans and the grant are under the same locks. Independent
                                    // writers do not need a gate or an entry in the waiting queue.
                                    if (blockers == null)
                                    {
                                        foreach (string tableName in tablesNames)
                                            transactionUnit.AddTransactionWriteTable(tableName, null);
                                        return;
                                    }

                                    waiter = new WriteReservationWaiter(transactionThreadId, tablesNames, blockers);
                                    _writeWaiters.Add(transactionThreadId, waiter);
                                    _writeWaiterSequence.Add(transactionThreadId);

                                    // Blockers are monotonic while the waiter is queued: a later conflicting
                                    // request cannot pass it, and an earlier waiter keeps the same transaction id
                                    // after its reservation is granted. Only transaction removal can unblock it.
                                    if (requiresDeadlockDetection)
                                    {
                                        foreach (int blocker in blockers)
                                        {
                                            if (WaitPathExists(blocker, transactionThreadId, new HashSet<int>()))
                                            {
                                                deadlock = true;
                                                break;
                                            }
                                        }
                                    }
                                }

                                if (!deadlock && waiter.Blockers.Count == 0)
                                {
                                    RemoveWriteWaiterUnderLock(transactionThreadId);
                                    foreach (string tableName in tablesNames)
                                        transactionUnit.AddTransactionWriteTable(tableName, null);
                                }
                            }
                        }
                        finally
                        {
                            _sync_transactions.ExitReadLock();
                        }

                        if (transactionMissing)
                        {
                            if (waiter != null)
                                RemoveWriteWaiterUnderLock(transactionThreadId);
                        }
                        else if (deadlock)
                        {
                            RemoveWriteWaiterUnderLock(transactionThreadId);
                        }
                        else if (waiter != null && waiter.Blockers.Count == 0)
                        {
                            reservationGranted = true;
                        }
                    }

                    if (reservationGranted)
                    {
                        waiter.Gate.Dispose();
                        return;
                    }

                    if (transactionMissing)
                    {
                        if (waiter != null)
                            waiter.Gate.Dispose();
                        return;
                    }
                    if (deadlock)
                    {
                        terminatingForDeadlock = true;
                        Exception cleanupFailure = null;
                        try
                        {
                            waiter.Gate.Dispose();
                        }
                        catch (Exception cleanupException)
                        {
                            cleanupFailure = cleanupException;
                        }

                        try
                        {
                            this.UnregisterTransaction(owner);
                        }
                        catch (Exception cleanupException)
                        {
                            cleanupFailure = cleanupFailure == null
                                ? cleanupException
                                : DBreezeException.CombineFailures(cleanupFailure, cleanupException);
                        }

                        throw cleanupFailure == null
                            ? DBreezeException.Throw(DBreezeException.eDBreezeExceptions.TRANSACTION_IN_DEADLOCK)
                            : DBreezeException.Throw(DBreezeException.eDBreezeExceptions.TRANSACTION_IN_DEADLOCK, cleanupFailure);
                    }

                    waiter.Gate.Wait();
                }
            }
            catch (Exception ex)
            {
                if (terminatingForDeadlock)
                    throw;

                Exception failure = ex;
                lock (_sync_dl)
                {
                    WriteReservationWaiter registeredWaiter;
                    if (waiter != null &&
                        _writeWaiters.TryGetValue(transactionThreadId, out registeredWaiter) &&
                        Object.ReferenceEquals(waiter, registeredWaiter))
                        RemoveWriteWaiterUnderLock(transactionThreadId);
                }

                if (waiter != null)
                {
                    try
                    {
                        waiter.Gate.Dispose();
                    }
                    catch (Exception cleanupException)
                    {
                        failure = DBreezeException.CombineFailures(failure, cleanupException);
                    }
                }

                try
                {
                    this.UnregisterTransaction(owner);
                }
                catch (Exception cleanupException)
                {
                    failure = DBreezeException.CombineFailures(failure, cleanupException);
                }

                throw DBreezeException.Throw(
                    DBreezeException.eDBreezeExceptions.TRANSACTION_TABLE_WRITE_REGISTRATION_FAILED,
                    failure);
            }
        }

        #endregion //Eliminating Deadlocks. Registering tables for write before starting transaction operations


        /// <summary>
        /// Can return NULL (if DbIsNotOperatable)
        /// </summary>
        /// <param name="tableName"></param>
        /// <param name="owner"></param>
        /// <returns></returns>
        public LTrie GetTable_WRITE(string tableName, TransactionUnit owner)
            => GetTableForWrite(tableName, owner, false);

        internal LTrie GetTableForWrite(string tableName, TransactionUnit owner, bool restoreSource, string restoreFrom = null)
        {
            if (!this._engine.DBisOperable)
                return null;

            int transactionThreadId = owner.TransactionThreadId;
            if (!owner.Finishing)
            {
                if (Environment.CurrentManagedThreadId != transactionThreadId)
                {
                    this.UnregisterTransaction(owner);

                    throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.TRANSACTION_CANBEUSED_FROM_ONE_THREAD);
                }


                // Reject an unrepresentable name before reserving it or aborting prior writes.
                if (!Ascii.IsValid(tableName))
                    DbUserTables.NameEncoding.GetByteCount(tableName.AsSpan());
                //We must put Get_Table_Write through the same bottleneck as RegisterWriteTablesForTransaction
                this.RegisterWriteTablesForTransaction(owner, new List<string>(1) { tableName }, false);
                //it will wait here till table for writing, reserved by other thread is released

                LTrie tbl = null;

                try
                {
                    tbl = this._engine.DBreezeSchema.GetTable(tableName, owner.Transaction, restoreSource, restoreFrom: restoreFrom);

                    //Adding table to transaction unit with the ITransactable interface
                    owner.AddTransactionWriteTable(tableName, tbl);    //added together with ITransactable

                    //TODO  -   THIS TABLE LTrie must be Interfaced
                    //Telling to the table that transactionThreadId Thread will modify it
                    tbl.ModificationThreadId(transactionThreadId);
                    tbl.BranchWriter = owner;

                }
                catch (Exception error) when ((restoreSource && error is System.IO.FileNotFoundException or System.IO.InvalidDataException)
                    || (restoreFrom != null && error is ArgumentException { ParamName: "newTableFullPath" }))
                {
                    // A rejected restore leaves the caller free to finish unrelated writes.
                    throw;
                }
                catch (Exception)
                {
                    //Exception must come from Schema, by in-ability to get the table
                    this.UnregisterTransaction(owner);

                    //CIRCULAR PARTLY
                    throw;
                }

                return tbl;
            }
            else
            {
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.TRANSACTION_DOESNT_EXIST);
            }
        }


        /// <summary>
        /// Can return NULL if table doesn't exist
        /// Can return NULL (if DbIsNotOperatable)
        /// 
        /// Differs from GetTable_Write:
        /// 1. table is not registered for Write;
        /// 2. Table is not created, if doesn't exist.
        /// </summary>
        /// <param name="tableName"></param>
        /// <param name="owner"></param>
        /// <param name="ignoreThreadIdCheck"></param>
        /// <returns></returns>
        public LTrie GetTable_READ(string tableName, TransactionUnit owner, bool ignoreThreadIdCheck = false)
        {           
            if (!this._engine.DBisOperable)
                return null;

            int transactionThreadId = owner.TransactionThreadId;
            if (!owner.Finishing)
            {
                if (!ignoreThreadIdCheck && Environment.CurrentManagedThreadId != transactionThreadId)
                {
                    this.UnregisterTransaction(owner);
                    throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.TRANSACTION_CANBEUSED_FROM_ONE_THREAD);
                }

                LTrie tbl = null;

                try
                {
                    tbl = this._engine.DBreezeSchema.GetTable(tableName, owner.Transaction, existingOnly: true);
                }
                // Invalid input was rejected before opening a table. Keep earlier writes active.
                catch (Exception error) when (error is not EncoderFallbackException)
                {
                    //Exception must come from Schema, by in-ability to get the table
                    this.UnregisterTransaction(owner);

                    //CIRCULAR PARTLY
                    throw;
                }

                return tbl;
            }
            else
            {
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.TRANSACTION_DOESNT_EXIST);
            }
        }



    

        public void Commit(TransactionUnit owner)
        {
            if (!this._engine.DBisOperable)
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.DB_IS_NOT_OPERABLE,this._engine.DBisOperableReason,new Exception());

            if (!owner.Finishing)
            {
                owner.CaptureWriteTables(out var first, out var tablesForTransaction);
                if (first == null)
                    return;

                var pending = owner.Transaction.tsh?.PendingText;
                if (tablesForTransaction == null && pending == null)
                {
                    try
                    {
                        first.SingleCommit();
                    }
                    catch (TableNotOperableException)
                    {
                        _engine.DBisOperable = false;
                        _engine.DBisOperableReason = "TransactionsCoordinator.Commit tablesForTransaction.Count = 1";
                        throw;
                    }
                }
                else
                    CommitGroup(owner, tablesForTransaction ?? new List<ITransactable> { first }, pending);
            }
            else
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.TRANSACTION_DOESNT_EXIST);
        }

        private void CommitGroup(TransactionUnit owner, List<ITransactable> tables,
            Dictionary<string, HashSet<uint>> pending)
        {
            var journal = _engine._transactionsJournal;
            ulong number = journal.GetTransactionNumber();
            var indexer = pending == null ? null : _engine.DeferredIndexer;
            bool queueLocked = false;
            LTrie queue = null;
            try
            {
                try
                {
                    foreach (var table in tables)
                    {
                        journal.AddTableForTransaction(number, table);
                        table.ITRCommit();
                    }

                    if (pending != null)
                    {
                        // Do not block unrelated queue operations during document preparation.
                        byte[] payload = TextSearch.TextDeferredIndexer.Encode(pending);
                        System.Threading.Monitor.Enter(indexer.SyncRoot, ref queueLocked);
                        queue = indexer.StageText(payload);
                        queue.ITRCommit();
                        Storage.DurabilityTestHooks.Hit("wabi.queue-prepared");
                    }
                }
                catch (Exception prepareError)
                {
                    try
                    {
                        owner.Transaction.DiscardRolledBackIndexes();
                        queue?.ITRRollBack();
                        foreach (var table in tables)
                            table.ITRRollBack();
                        journal.RemoveTransactionFromDictionary(number);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception rollbackError)
                    {
                        _engine.DBisOperable = false;
                        _engine.DBisOperableReason = "TransactionsCoordinator.Commit tablesForTransaction.Count > 1";
                        throw DBreezeException.CombineFailures(prepareError, rollbackError);
                    }
                    throw;
                }

                try
                {
                    journal.FinishGroup(number, queue);
                    // Publish while still owning every participant and the queue.
                    if (queue != null)
                        indexer.TrackCommittedText(pending);
                }
                catch (OperationCanceledException) when (queue == null) { throw; }
                catch
                {
                    // Once the decision may be durable only recovery can resolve it.
                    _engine.DBisOperable = false;
                    _engine.DBisOperableReason = "TransactionsCoordinator.Commit FinishTransaction";
                    throw;
                }
            }
            finally
            {
                if (queueLocked)
                    System.Threading.Monitor.Exit(indexer.SyncRoot);
            }
        }

        public void Rollback(TransactionUnit owner)
        {
            if (!this._engine.DBisOperable)
                return;

            if (!owner.Finishing)
            {
                owner.CaptureWriteTables(out var first, out var tablesForTransaction);
                if (first == null)
                    return;

                if (tablesForTransaction == null)
                {
                    try
                    {
                        first.SingleRollback();
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    //catch (System.Threading.ThreadAbortException ex)
                    //{
                    //    //We don'T make DBisOperable = false;                         
                    //    throw ex;
                    //}
                    catch (Exception)
                    {
                        this._engine.DBisOperable = false;
                        this._engine.DBisOperableReason = "TransactionsCoordinator.Rollback tablesForTransaction.Count = 1";
                        //CASCADE, WHICH MUST BRING TO DB is not opearatbale state
                        throw;
                    }
                    
                }
                else
                {                   
                    //Rollback MANY AT ONCE
                    try
                    {
                        foreach (var tt1 in tablesForTransaction)
                        {
                            tt1.SingleRollback();
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    //catch (System.Threading.ThreadAbortException ex1)
                    //{
                    //    //We don'T make DBisOperable = false;                         
                    //    throw ex1;
                    //}
                    catch (Exception)
                    {
                        //CASCADE, WHICH MUST BRING TO DB is not opearatbale state
                        this._engine.DBisOperable = false;
                        this._engine.DBisOperableReason = "TransactionsCoordinator.Rollback tablesForTransaction.Count > 1";
                        throw;
                    }
                }
            }
            else
            {
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.TRANSACTION_DOESNT_EXIST);
            }
        }


        /// <summary>
        /// Normal Engine Stop, usually in case of Main Thread or DLL disposing
        /// </summary>
        public void StopEngine()
        {
            this._engine.DBisOperable = false;
            this._engine.DBisOperableReason = "TransactionsCoordinator.StopEngine";

            this.UnregisterAllTransactions();

            //No need to Dispose Gator
            //ThreadsGator.Dispose();
        }



    }
}
