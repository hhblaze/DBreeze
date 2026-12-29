/* 
  Copyright (C) 2012 dbreeze.tiesky.com / Alex Solovyov / Ivars Sudmalis.
  It's free software for those who think that it should be free.
*/

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using DBreeze.LianaTrie;
using DBreeze.Exceptions;
using DBreeze.DataTypes;
using DBreeze.Tries;
using DBreeze.SchemeInternal;
using DBreeze.Utils;
using DBreeze.TextSearch;
//using System.Threading.Tasks;

namespace DBreeze.Transactions
{
    /// <summary>
    /// Transaction
    /// </summary>
    public partial class Transaction:IDisposable
    {
        /// <summary>
        /// Creating thread id. Assigning this field does not transfer the transaction.
        /// </summary>
        public int ManagedThreadId = 0;
        internal readonly int OwnerThreadId;
        internal TransactionUnit _transactionUnit = null;
        // The lifetime token also guards against repeated Dispose() calls.
        internal readonly TransactionReadLifetime ReadLifetime = new TransactionReadLifetime();

        bool disposed = false;

        /// <summary>
        /// DateTime.UtcNow.Ticks - time of transaction creation
        /// Used with the original thread id for diagnostics.
        /// </summary>
        public long CreatedUdt = DateTime.UtcNow.Ticks;

        /// <summary>
        /// 0 - standard transaction, 1 - locked transaction (Shared Exclusive)
        /// </summary>
        int _transactionType = 0;

        /// <summary>
        /// TextSearchHandler instance
        /// </summary>
        internal TextSearchHandler tsh = null;

        /// <summary>
        /// Speeding up, space economy. Represents a mechanism helping to store entites into the memory, before insert or remove.
        /// Operations are flushed explicitly or by Commit (first removed, then inserted),
        /// sorted by key ascending. Assigning a different sorter does not redirect transaction operations.
        /// </summary>
        public RandomKeySorter RandomKeySorter;

        // Keep the public fields for existing clients. A field assignment cannot
        // change the registered owner or redirect this transaction's queued work.
        private readonly RandomKeySorter _ownedSorter;
                

        /// <summary>
        /// Transaction
        /// </summary>
        /// <param name="transactionType"></param>
        /// <param name="transactionUnit"></param>
        /// <param name="lockType"></param>
        /// <param name="tables"></param>
        internal Transaction(int transactionType, TransactionUnit transactionUnit, eTransactionTablesLockTypes lockType, params string[] tables)
        {
            _transactionType = transactionType;
            OwnerThreadId = Environment.CurrentManagedThreadId;
            ManagedThreadId = OwnerThreadId;
            _transactionUnit = transactionUnit;
            RandomKeySorter = _ownedSorter = new RandomKeySorter { _t = this };

            if (transactionType == 1)
                _transactionUnit.TransactionsCoordinator.GetSchema.Engine._transactionTablesLocker.AddSession(lockType, tables);
        }

        /// <summary>
        /// Transactions are deliberately thread-bound. Parallel read APIs explicitly opt out
        /// of this check; all state-changing operations must stay on the creating thread.
        /// </summary>
        internal void EnsureTransactionOwner()
        {
#if NET35 || NETr40
            int currentThreadId = System.Threading.Thread.CurrentThread.ManagedThreadId;
#else
            int currentThreadId = Environment.CurrentManagedThreadId;
#endif
            _transactionUnit.EnsureActive();
            if (currentThreadId != OwnerThreadId)
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.TRANSACTION_CANBEUSED_FROM_ONE_THREAD);
        }

        /// <summary>
        /// 
        /// </summary>
        public void Dispose()
        {
            lock (sync_openTable)
            {
                if (disposed)
                    return;
                disposed = true;
            }

            ReadLifetime.Invalidate();
            DiscardBM25();
            tsh?.ClearQueryBlock();
            Exception firstException = null;

            try
            {
                this._transactionUnit.TransactionsCoordinator.UnregisterTransaction(_transactionUnit);
            }
            catch (Exception ex)
            {
                firstException = ex;
            }

            _ownedSorter.Reset();
            transactionWriteTables.Clear();
            transactionReadTables.Clear();
            _lastReadTableName = null;
            _lastReadTable = null;
#if NET6FUNC || NET472
            _vectorTransactionHandler = null;
#endif

            // Locked transactions may legally be disposed by a finally block running on a
            // different thread. Release the session by its stored owner id, not by current id.
            if (_transactionType == 1)
            {
                try
                {
                    _transactionUnit.TransactionsCoordinator.GetSchema.Engine._transactionTablesLocker.RemoveSession(OwnerThreadId);
                }
                catch (Exception ex)
                {
                    if (firstException == null)
                        firstException = ex;
                }
            }

            if (firstException != null)
                throw firstException;
        }

        private bool _valuesLazyLoadingIsOn = true;
        /// <summary>
        /// When it's on iterators return Row with the key and a pointer to the value.
        /// <para>Value will be read out when we call it Row.Value.</para>
        /// <para>When it's off we read value together with the key in one round</para>
        /// <para>Default is true</para>
        /// </summary>
        public bool ValuesLazyLoadingIsOn
        {
            get { return _valuesLazyLoadingIsOn; }
            set { _valuesLazyLoadingIsOn = value; }
        }


        #region "Reserving tables for write, to avoid Deadlocks"

        bool syncroTablesIsDone = false;

        /// <summary>
        /// Use before any table modification command inside of the transaction.
        /// <para>In case if transaction is going to modify only 1 table, reservation is not necessary, there is no danger of the deadlock.</para>
        /// <para></para>
        /// <para>Table Names available patterns:</para>
        /// <para>$ * #</para>
        /// <para>* - 1 or more of any symbol kind (every symbol after * will be cutted): Items* U Items123/Pictures</para>
        /// <para># - symbols (except slash) followed by slash and minimum another symbol: Items#/Picture U Items123/Picture</para>
        /// <para>$ - 1 or more symbols except slash (every symbol after $ will be cutted): Items$ U Items123;  Items$ !U Items123/Pictures </para>
        /// </summary>
        /// <param name="tablesNamesPatterns">can be either tableName or pattern like Articles#/Items*</param>
        public void SynchronizeTables(IList<string> tablesNamesPatterns)
        {
            EnsureTransactionOwner();

            this.CheckIfTransactionHasTablesRegisteredForWrite(tablesNamesPatterns);

            List<string> correctedPatterns = new List<string>();

            //Checking every of the supplied patter for consistency and getting changed patterns in case of *
            foreach (var tnp in tablesNamesPatterns)
            {
                correctedPatterns.Add(DbUserTables.UserTablePatternIsOk(tnp));
            }

            this._transactionUnit.TransactionsCoordinator.RegisterWriteTablesForTransaction(_transactionUnit, correctedPatterns,true);
        }

        /// <summary>
        ///  Use before any table modification command inside of transaction
        /// <para>In case if transaction is going to modify only 1 table, reservation is not necessary, there is no danger of the deadlock.</para>
        /// <para></para>
        /// <para>Table Names available patterns:</para>
        /// <para>$ * #</para>
        /// <para>* - 1 or more of any symbol kind (every symbol after * will be cutted): Items* U Items123/Pictures</para>
        /// <para># - symbols (except slash) followed by slash and minimum another symbol: Items#/Picture U Items123/Picture</para>
        /// <para>$ - 1 or more symbols except slash (every symbol after $ will be cutted): Items$ U Items123;  Items$ !U Items123/Pictures </para>
        /// </summary>
        /// <param name="tablesNamesPatterns"></param>
        public void SynchronizeTables(params string[] tablesNamesPatterns)
        {
            ArgumentNullException.ThrowIfNull(tablesNamesPatterns, "source");
            SynchronizeTables((IList<string>)tablesNamesPatterns);
        }

        private void CheckIfTransactionHasTablesRegisteredForWrite(IList<string> tablesNames)
        {
            if (syncroTablesIsDone)
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.TRANSACTION_TABLES_RESERVATION_CANBEDONE_ONCE, new Exception());

            //syncroTablesIsDone = false;
            syncroTablesIsDone = true;
            //Reservation can be done only once, before calls of any write function.

            if (tablesNames.Count()<1)
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.TRANSACTION_TABLES_RESERVATION_LIST_MUSTBEFILLED, new Exception());

            if (this._transactionUnit.TransactionWriteTablesCount > 0)
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.TRANSACTION_TABLES_RESERVATION_FAILED, new Exception());
        }

        #endregion


        #region "Get Table Counter"
        // Keys are the exact schema keys used for acquisition, including the prefix.
        private Dictionary<string, ulong> _openTable = new();
        private readonly object sync_openTable = new();

        // The coordinator calls this once, after rollback has unwound. A late
        // Dispose must not decrement a subsequent owner's usage of the same name.
        internal void ReleaseOpenTables()
        {
            Dictionary<string, ulong> acquired;
            lock (sync_openTable)
            {
                acquired = _openTable;
                _openTable = null;
            }
            if (acquired.Count != 0)
                _transactionUnit.TransactionsCoordinator.GetSchema.CloseTables(acquired);
        }

        internal void AddOpenTable(string schemaKey)
        {
            lock (sync_openTable)
            {
                if (!disposed && _openTable != null)
                {
                    ref ulong count = ref System.Runtime.InteropServices.CollectionsMarshal
                        .GetValueRefOrAddDefault(_openTable, schemaKey, out _);
                    count++;
                    return;
                }
            }

            // A cross-thread reader acquired a handle while the transaction was ending.
            // Release just that acquisition outside the transaction lock.
            _transactionUnit.TransactionsCoordinator.GetSchema.CloseTables(
                new Dictionary<string, ulong> { [schemaKey] = 1 });
            throw new ObjectDisposedException(nameof(Transaction));
        }

        #endregion


        #region "Write Tables Cache, Performance Booster For Bulk Inserts, Updates and Removes"
        /// <summary>
        /// Small buffer for the tables where we are going to write in.
        /// It will boost performance in case of Bulk inserts or updates
        /// </summary>
        Dictionary<string, LTrie> transactionWriteTables = new Dictionary<string, LTrie>();

        /// <summary>
        /// Automatically tries to take Write Table from buffer or from system, throws exception if smth. happens
        /// </summary>
        /// <param name="tableName"></param>
        /// <returns></returns>
        internal LTrie GetWriteTableFromBuffer(string tableName)
        {
            EnsureTransactionOwner();
            return GetWriteTableForCurrentOwner(tableName);
        }

        private LTrie GetWriteTableForCurrentOwner(string tableName)
        {
            LTrie table = null;

            transactionWriteTables.TryGetValue(tableName, out table);

            if (table == null)
            {
                table = this._transactionUnit.TransactionsCoordinator.GetTable_WRITE(tableName, _transactionUnit);
                
                if (table == null)
                    throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.DB_IS_NOT_OPERABLE, this._transactionUnit.TransactionsCoordinator.GetSchema.Engine.DBisOperableReason,new Exception());

                transactionWriteTables.Add(tableName, table);

            }

            return table;
        }
        #endregion

        #region "Read Tables Cache, Performance Booster"

        /// <summary>
        /// Small buffer for the tables, we are going to read from.
        /// </summary>
        Dictionary<string, Rtbe> transactionReadTables = new Dictionary<string, Rtbe>();
        string _lastReadTableName;
        Rtbe _lastReadTable;

        /// <summary>
        /// Technical class, who holds reference to the table and its last modification dts
        /// ReadTableElement
        /// </summary>
        private class Rtbe
        {
            public LTrie Ltrie { get; set; }
            public long dtTableFixed { get; set; }
            public ITrieRootNode ReadRoot { get; set; }
        }

        private bool IsTableReservedForWrite(string tableName)
        {
            if (this._transactionUnit.TransactionWriteTablesCount == 0)
            {
                DBreeze.Storage.CommittedReadDiagnostics.ReservationBypass();
                return false;
            }
            return this._transactionUnit.If_TableIsReservedForWrite(tableName);
        }

        /// <summary>
        /// IS USED BY NON-RANGE SELECTS OPERATORS
        /// Retuns LTrie (or later by necessity ITrie) and as out variable ReadRootNode which must be used for READ FUNC data acquiring.
        /// READ FUNCs calling this proc will receive table and as out var. root, this root will be supplied to the trie.
        /// If root is null, then write root will be used.
        /// If table is null - table doesn't exist.
        /// </summary>
        /// <param name="tableName"></param>
        /// <param name="root"></param>
        /// <returns></returns>
        private LTrie GetReadTableFromBuffer(string tableName, out ITrieRootNode root)
        {
            return GetReadTableFromBuffer(tableName, out root, false);

            ////Can be changed on interface ITrie by necessity.

            ////In discussion, if we need to compare threadsIds, normally transaction can be used only from one thread, but it will be checked
            ////by GetTable_READ. In case if we take table from cache, may be it's not necessary to check.
            ////if (System.Threading.Thread.CurrentThread.ManagedThreadId != transactionThreadId)
            ////{
            ////    this.UnregisterTransaction(transactionThreadId);

            ////    throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.TRANSACTION_CANBEUSED_FROM_ONE_THREAD);
            ////}

            //LTrie table = null;
            //Rtbe rtbe = null;
            //long dtTableFixed = 0;
            //root = null;

            //transactionReadTables.TryGetValue(tableName, out rtbe);

            //if (rtbe == null)
            //{
            //    table = this._transactionUnit.TransactionsCoordinator.GetTable_READ(tableName, this.ManagedThreadId);

            //    if (table == null)
            //        return null;    //returns null (may be table doesn't exist it's ok for READ FUNCs)

            //    //Adding to Open Table Counter
            //    AddOpenTable(tableName);

            //    //Checking READ_SYNCHRO
            //    if (this._transactionUnit.If_TableIsReservedForWrite(tableName))
            //    {
            //        //YES, we want to read from writeRoot, so transaction who is writing will fetch always changed data
            //        //root stays null and will be handeld by LTrie
            //        return table;
            //    }

            //    //NO, we want to read, getting new read node, remembering when table was fixed (Commited or Rollbacked)
            //    root = table.GetTrieReadNode(out dtTableFixed);

            //    transactionReadTables.Add(tableName, new Rtbe() { Ltrie = table, dtTableFixed = dtTableFixed, ReadRoot = root });

            //    return table;
            //}
            //else
            //{
            //    //Table was found in the cache

            //    //Checking READ_SYNCHRO
            //    if (this._transactionUnit.If_TableIsReservedForWrite(tableName))
            //    {
            //        //YES, we want to read from writeRoot, so transaction who is writing will fetch always changed data
            //        //root stays null and will be handeld by LTrie
            //        return rtbe.Ltrie;
            //        //return table;
            //    }

            //    //NO, we want to read, getting new read node

            //    //Checking rtbe modification date
            //    if (rtbe.dtTableFixed != rtbe.Ltrie.DtTableFixed)
            //    {


            //        //Our table cached read-node not actual anymore, data was changed

            //        //after last acquiring of the read node, data was changed, so we need new root node
            //        //root = table.GetTrieReadNode(out dtTableFixed);
            //        root = rtbe.Ltrie.GetTrieReadNode(out dtTableFixed);

            //        //Refreshing cache data.
            //        transactionReadTables[tableName].dtTableFixed = dtTableFixed;
            //        transactionReadTables[tableName].ReadRoot = root;

            //        if (root == null)
            //            return null;    //Table is not operable
            //    }
            //    else
            //    {
            //        //old read-root can be used
            //        root = rtbe.ReadRoot;
            //    }

            //    return rtbe.Ltrie;
            //}


        }

        /// <summary>
        /// <para>Will be used when getting new table for ReadVisibilityScope=true in this transaction.</para>
        /// If true, will create new read-table, if false, will try to reuse cached (once created) existing read-table (or create new cached READ-TABLE).
        /// <para>Switch ReadVisibilityScopeModifier_GenerateNewTableForRead can be changed many times during transaction.</para>
        /// May be switched to true, before call Select...,AsReadVisibilityScope = true, then can be switched back.
        /// </summary>
        public bool ReadVisibilityScopeModifier_GenerateNewTableForRead=false;
        /// <summary>
        /// <para>Works in case if ReadVisibilityScopeModifier_GenerateNewTableForRead = true.</para>
        /// <para>When true, will show also updated, but not committed changes, to the moment of request.</para>
        /// <para>Default is false</para>
        /// </summary>
        public bool ReadVisibilityScopeModifier_DirtyRead = false;

        /// <summary>
        /// Retuns LTrie (or later by necessity ITrie) and as out variable ReadRootNode which must be used for READ FUNC data acquiring.
        /// READ FUNCs calling this proc will receive table and as out var. root, this root will be supplied to the trie.
        /// If root is null, then write root will be used.
        /// If table is null - table doesn't exist.
        /// </summary>
        /// <param name="tableName"></param>
        /// <param name="root"></param>
        /// <param name="AsForRead"></param>
        /// <returns></returns>
        private LTrie GetReadTableFromBuffer(string tableName, out ITrieRootNode root, bool AsForRead)
            => GetReadTableFromBuffer(tableName, out root, AsForRead, false, out _);

        private LTrie GetReadTableFromBuffer(string tableName, out ITrieRootNode root, bool AsForRead,
            bool pointLookup, out bool writerPoint)
        {
            _transactionUnit.EnsureActive();
            writerPoint = false;
            root = null;
            LTrie table;
            Rtbe rtbe;
            long dtTableFixed;

            // Readers on other threads always get their own root and never
            // use or update the creating thread's table cache.
            bool ignoreThreadIdCheck = Environment.CurrentManagedThreadId != OwnerThreadId;

            //READ VISIBILITY SCOPE MODIFIER
            //When we don't want to reuse cached READ_TABLE, but create the new one 
            //Switch ReadVisibilityScopeModifier_GenerateNewTableForRead can be changed many times during transaction.
            //May be switched on before call Select...,AsReadVisibilityScope = true, then can be switched back
            if (ignoreThreadIdCheck || (ReadVisibilityScopeModifier_GenerateNewTableForRead && AsForRead))
            {
                table = this._transactionUnit.TransactionsCoordinator.GetTable_READ(tableName, _transactionUnit, ignoreThreadIdCheck: ignoreThreadIdCheck);

                if (table == null)
                    return null;    //returns null (may be table doesn't exist it's ok for READ FUNCs)

                //if ReadVisibilityScopeModifier_DirtyRead true, will return also not committed changes
                if (!ReadVisibilityScopeModifier_DirtyRead)
                {
                    root = table.GetTrieReadNode(out dtTableFixed);                    
                }

                return table;
            }
            //////////////////////////////////////////////////////////////////////////// END READ VISIBILITY SCOPE MODIFIER            

            bool hit = _lastReadTable != null &&
                (ReferenceEquals(_lastReadTableName, tableName) ||
                 String.Equals(_lastReadTableName, tableName, StringComparison.Ordinal));
            if (hit)
            {
                rtbe = _lastReadTable;
                DBreeze.Storage.CommittedReadDiagnostics.TransactionFastHit();
            }
            else
            {
                DBreeze.Storage.CommittedReadDiagnostics.TransactionFastMiss();
                transactionReadTables.TryGetValue(tableName, out rtbe);
            }

            if (rtbe == null)
            {
                table = this._transactionUnit.TransactionsCoordinator.GetTable_READ(tableName, _transactionUnit);

                if (table == null)
                    return null;    //returns null (may be table doesn't exist it's ok for READ FUNCs)

                if (!AsForRead && IsTableReservedForWrite(tableName))
                {
                    if (!pointLookup || !table.CanUseCommittedPointLookup)
                        return table;
                    writerPoint = true;
                }

                //NO, we want to read, getting new read node, remembering when table was fixed (Committed or Rollbacked)
                root = table.GetTrieReadNode(out dtTableFixed);               

                rtbe = new Rtbe() { Ltrie = table, dtTableFixed = dtTableFixed, ReadRoot = root };
                transactionReadTables.Add(tableName, rtbe);
                _lastReadTableName = tableName;
                _lastReadTable = rtbe;

                return table;
            }
            else
            {
                //Table was found in the cache

                if (!AsForRead && IsTableReservedForWrite(tableName))
                {
                    if (!pointLookup || !rtbe.Ltrie.CanUseCommittedPointLookup)
                        return rtbe.Ltrie;
                    writerPoint = true;
                }

                //Checking rtbe modification date
                if (rtbe.dtTableFixed != rtbe.Ltrie.DtTableFixed)
                {


                    //Our table cached read-node not actual anymore, data was changed

                    //after last acquiring of the read node, data was changed, so we need new root node
                    //root = table.GetTrieReadNode(out dtTableFixed);
                    root = rtbe.Ltrie.GetTrieReadNode(out dtTableFixed);                   

                    //Refreshing cache data.
                    rtbe.dtTableFixed = dtTableFixed;
                    rtbe.ReadRoot = root;

                    if (root == null)
                        return null;    //Table is not operable
                }
                else
                {
                    //old read-root can be used
                    root = rtbe.ReadRoot;                   
                }

                // A cache hit already points at this entry, even after a root refresh.
                if (!hit)
                {
                    _lastReadTableName = tableName;
                    _lastReadTable = rtbe;
                }

                return rtbe.Ltrie;
            }

        }
        #endregion

        #region "Commit Rollback"

        /// <summary>
        /// Commits all changes made inside of the current transaction.
        /// </summary>
        public void Commit()
        {
            EnsureTransactionOwner();
            _ownedSorter.Flush();
            if (bm25 != null)
            {
                try { PrepareBM25(); }
                catch { Rollback(); throw; }
            }
            

            //Vector HNSW layer is forced to be flushed
#if NET6FUNC || NET472
            if (_vectorTransactionHandler != null)
                _vectorTransactionHandler.BeforeComit();
#endif

            tsh?.BeforeCommit();

            if (bm25Wake != null)
            {
                // Arm before the first participant can commit. The worker must
                // acquire the same writer reservation before reading the index.
                _transactionUnit.TransactionsCoordinator._engine.DeferredIndexer.ArmBM25(bm25Wake);
                bm25Wake = null;
            }
            this._transactionUnit.TransactionsCoordinator.Commit(_transactionUnit);

            tsh?.AfterCommit();

        }

        internal void DiscardRolledBackIndexes()
        {
            DiscardBM25();
            bm25Wake = null;
            // The roots were restored. Neither pending work nor cached graph
            // objects (including entry points) belong to the restored tables.
            tsh?.ClearQueryBlock();
            tsh = null;
#if NET6FUNC || NET472
            _vectorTransactionHandler = null;
#endif
        }

        /// <summary>
        /// Rollsback all changes made by current transaction before last Commit.
        /// </summary>
        public void Rollback()
        {
            EnsureTransactionOwner();
            try
            {
                this._transactionUnit.TransactionsCoordinator.Rollback(_transactionUnit);
            }
            finally
            {
                DiscardRolledBackIndexes();
                _ownedSorter.Reset();
            }
        }
        #endregion

        #region "Table Add Remove RenameKey"

        /// <summary>
        /// Queue a removal in the original sorter owned by this transaction.
        /// 
        /// Speeding up, space economy. Represents a mechanism helping to store entites into the memory, before insert or remove.
        /// Operations are flushed explicitly or by Commit (first removed, then inserted),
        /// sorted by key ascending.
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="key"></param>
        /// <param name="value"></param>
        public void RemoveRandomKeySorter<TKey>(string tableName, TKey key)
        {
            _ownedSorter.Remove(tableName, key);
        }

        /// <summary>
        /// Removes specified key, if it existed
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="key"></param>
        public void RemoveKey<TKey>(string tableName, TKey key)
        {
            bool WasRemoved = false;
            byte[] deletedValue = null;
            RemoveKey(tableName, key, out WasRemoved, false, out deletedValue);            
        }

        /// <summary>
        /// Removes specified key, if it exists.
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="key"></param>
        /// <param name="WasRemoved">indicates that key existed in the system, before removing</param>
        public void RemoveKey<TKey>(string tableName, TKey key, out bool WasRemoved)
        {
            byte[] deletedValue = null;
            RemoveKey(tableName, key, out WasRemoved,false,out deletedValue);
        }

        /// <summary>
        /// Removes specified key, if it exists. Return value which was deleted if WasRemoved is true.
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="key"></param>
        /// <param name="WasRemoved">indicates that key existed in the system, before removing</param>
        /// <param name="deletedValue">Will hold deleted value if WasRemoved is true</param>
        public void RemoveKey<TKey>(string tableName, TKey key, out bool WasRemoved, out byte[] deletedValue)
        {
            RemoveKey(tableName, key, out WasRemoved, true, out deletedValue);
        }

        /// <summary>
        /// Internal function.
        /// Removes specified key, if it exists. Can return value which was deleted if WasRemoved is true
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="key"></param>
        /// <param name="WasRemoved">indicates that key existed in the system, before removing</param>
        /// <param name="retrieveDeletedValue">indicates if system should retrieve deleted value</param>
        /// <param name="deletedValue"></param>
        private void RemoveKey<TKey>(string tableName, TKey key, out bool WasRemoved, bool retrieveDeletedValue, out byte[] deletedValue)
        {
            WasRemoved = false;
            LTrie table = GetWriteTableFromBuffer(tableName);

            byte[] btKey = DataTypesConvertor.ConvertKey<TKey>(key);
            table.Remove(ref btKey, out WasRemoved, retrieveDeletedValue, out deletedValue);
        }

        /// <summary>
        /// Removes all records in the table
        /// </summary>
        /// <param name="tableName"></param>
        /// <param name="withFileRecreation">also recreates table file, if true</param>
        public void RemoveAllKeys(string tableName, bool withFileRecreation)
        {
            EnsureTransactionOwner();
            RequireIndexMaintenanceReady(tableName);
            LTrie table = GetWriteTableFromBuffer(tableName);
            // Another writer may have committed while we waited for ownership.
            RequireIndexMaintenanceReady(tableName);
            table.RemoveAll(withFileRecreation);
            tsh?.ForgetTable(tableName);
#if NET6FUNC || NET472
            _vectorTransactionHandler?.ForgetTable(tableName);
#endif
        }

        /// <summary>
        /// Renames key old its value on the new one
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="oldKey"></param>
        /// <param name="newKey"></param>
        public void ChangeKey<TKey>(string tableName, TKey oldKey,TKey newKey)
        {
            byte[] ptrToNewKey = null;
            bool WasChanged = false;
            this.ChangeKey(tableName, oldKey, newKey, out ptrToNewKey, out WasChanged);

            //LTrie table = GetWriteTableFromBuffer(tableName);

            //byte[] btOldKey = DataTypesConvertor.ConvertKey<TKey>(oldKey);
            //byte[] btNewKey = DataTypesConvertor.ConvertKey<TKey>(newKey);

            //table.ChangeKey(ref btOldKey,ref btNewKey);
        }

        /// <summary>
        /// Renames key on the new one
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="oldKey"></param>
        /// <param name="newKey"></param>
        /// <param name="ptrToNewKey">return pointer to the new value in the file (always 8 bytes)</param>
        public void ChangeKey<TKey>(string tableName, TKey oldKey, TKey newKey,out byte[] ptrToNewKey)
        {
            ptrToNewKey = null;
            bool WasChanged = false;
            this.ChangeKey(tableName, oldKey, newKey, out ptrToNewKey, out WasChanged);

            //ptrToNewKey = null;
            //LTrie table = GetWriteTableFromBuffer(tableName);

            //byte[] btOldKey = DataTypesConvertor.ConvertKey<TKey>(oldKey);
            //byte[] btNewKey = DataTypesConvertor.ConvertKey<TKey>(newKey);

            //table.ChangeKey(ref btOldKey, ref btNewKey,out ptrToNewKey);
        }

        /// <summary>
        /// Renames key on the new one
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="oldKey"></param>
        /// <param name="newKey"></param>
        /// <param name="ptrToNewKey">return pointer to the new value in the file (always 8 bytes)</param>
        /// <param name="WasChanged">indicates that oldKey existed and was succesfully changed</param>
        public void ChangeKey<TKey>(string tableName, TKey oldKey, TKey newKey, out byte[] ptrToNewKey, out bool WasChanged)
        {
            WasChanged = false;
            ptrToNewKey = null;
            // Reject invalid arguments before reserving or creating a table.
            if (oldKey is null || newKey is null)
                ThrowNullWriteKey();

            LTrie table = GetWriteTableFromBuffer(tableName);

            byte[] btOldKey = DataTypesConvertor.ConvertKey<TKey>(oldKey);
            byte[] btNewKey = DataTypesConvertor.ConvertKey<TKey>(newKey);

            table.ChangeKey(ref btOldKey, ref btNewKey, out ptrToNewKey, out WasChanged);
        }

        private void ThrowNullWriteKey()
        {
            EnsureTransactionOwner();
            throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.KEY_CANT_BE_NULL);
        }

        private LTrie GetDataBlockWriteTable(string tableName, byte[] initialPointer)
        {
            EnsureTransactionOwner();
            LTrieWriteCache.ValidateBlockPointerSize(initialPointer);
            return GetWriteTableForCurrentOwner(tableName);
        }

        /// <summary>
        /// Insert a dynamic size data block in the table storage, returns 16 bytes length identifier
        /// <para></para>
        /// which can be stored in a table value from specified index.
        /// <para></para>
        /// Retrieve such DataBlock we can using Row.GetDataBlock.
        /// <para>The same statement is used to update datablock, received value must update row value who holds reference to it.</para>
        /// <para>Must be used as row column with dynamic length</para>
        /// </summary>
        /// <param name="tableName"></param>
        /// <param name="initialPointer">if null creates new data block, if not null tries to overwrite existing data block</param>
        /// <param name="data"></param>
        /// <returns>returns created data block parameters of fixed 16 bytes length, which can be stored in the row value
        /// <para>and later reused for getting data block back</para>
        /// </returns>
        public byte[] InsertDataBlock(string tableName, byte[] initialPointer, byte[] data)
        {
            LTrie table = GetDataBlockWriteTable(tableName, initialPointer);

            return table.InsertDataBlock(ref initialPointer, ref data);
        }

        /// <summary>
        /// Modification of InsertDataBlock.
        /// Insert a dynamic size data block in the table storage, returns a fixed 16 bytes length identifier -
        /// it never changes even the value is updated.
        /// </summary>
        /// <param name="tableName"></param>
        /// <param name="initialPointer">if null creates new data block, if not null tries to overwrite existing data block</param>
        /// <param name="data"></param>        
        /// <returns></returns>        
        public byte[] InsertDataBlockWithFixedAddress<TValue>(string tableName, byte[] initialPointer, TValue data)
        {
            byte[] refToDataBlock = null;
            LTrie table = GetDataBlockWriteTable(tableName, initialPointer);
            bool state = table.OverWriteIsAllowed;
            byte[] dt = null;           
            
            dt = DataTypesConvertor.ConvertValue<TValue>(data);

            if (initialPointer._IfDynamicDataPointerIsEmpty())
            {
                refToDataBlock = table.InsertDataBlock(ref initialPointer, ref dt);
                refToDataBlock = table.InsertDataBlock(ref initialPointer, ref refToDataBlock);              
                return refToDataBlock;                
            }
            else
            {
                if (System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(initialPointer.AsSpan(12)) != 16)
                    throw new ArgumentException("A fixed address must reference a 16-byte descriptor.", nameof(initialPointer));
                refToDataBlock = this.SelectDataBlock(tableName, initialPointer);
                if (refToDataBlock is not { Length: 16 })
                    throw new InvalidOperationException("The fixed block descriptor is incomplete.");

                refToDataBlock = table.InsertDataBlock(ref refToDataBlock, ref dt);

                table.OverWriteIsAllowed = true;
                try
                {
                    table.InsertDataBlock(ref initialPointer, ref refToDataBlock);
                }
                finally
                {
                    table.OverWriteIsAllowed = state;
                }
                return initialPointer;
            }
        }

        /// <summary>
        /// Another way (second is via row by index where pointer is stored) to get stored data block
        /// </summary>
        /// <param name="tableName"></param>
        /// <param name="ptrToDataBlock">16 byte pointer identifier, received after insertDataBlock</param>
        /// <returns></returns>
        public byte[] SelectDataBlock(string tableName, byte[] ptrToDataBlock)
        {
            ITrieRootNode readRoot = null;
            LTrie table = GetReadTableFromBuffer(tableName, out readRoot);

            
            if (table == null)
            {
                return null;
            }
            else
            {
                return table.SelectDataBlock(ref ptrToDataBlock, !(readRoot == null));
            }
        }

        /// <summary>
        /// Gets data block with fixed identifier saved via InsertDataBlockWithFixedAddress
        /// </summary>
        /// <param name="tableName"></param>
        /// <param name="ptrToDataBlock"></param>
        /// <returns></returns>
        public TValue SelectDataBlockWithFixedAddress<TValue>(string tableName, byte[] ptrToDataBlock)
        {            
            byte[] refToDataBlock = this.SelectDataBlock(tableName, ptrToDataBlock);
            return DataTypesConvertor.ConvertBack<TValue>(this.SelectDataBlock(tableName, refToDataBlock));
        }



        /// <summary>
        /// Queue an insert in the original sorter owned by this transaction.
        /// 
        /// Speeding up, space economy. Represents a mechanism helping to store entites into the memory, before insert or remove.
        /// Operations are flushed explicitly or by Commit (first removed, then inserted),
        /// sorted by key ascending.
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="key"></param>
        /// <param name="value"></param>
        public void InsertRandomKeySorter<TKey, TValue>(string tableName, TKey key, TValue value)
        {
            _ownedSorter.Insert(tableName, key, value);
        }


        /// <summary>
        /// Concept of the objects storage (read docu from 20170321)
        /// Automatically gets monotonically grown entity ID (automatically will be stored in table after commit).
        /// Table can contain and handle many monotonically grown identities, 
        /// but for that must be explicitely set addressOfIdentity
        /// </summary>
        /// <typeparam name="TIdentity">type of identity (long,ulong,int,uint,short,ushort)</typeparam>
        /// <param name="tableName">Table name</param>
        /// <param name="addressOfIdentity">by default is stored to th key address byte[]{0}</param>
        /// <param name="seed">Step of growth</param>
        /// <returns></returns>
        public TIdentity ObjectGetNewIdentity<TIdentity>(string tableName, byte[] addressOfIdentity = null, uint seed = 1)
        {
            EnsureTransactionOwner();
            Type td = typeof(TIdentity);
            int width = td == typeof(long) || td == typeof(ulong) ? 8
                : td == typeof(int) || td == typeof(uint) ? 4
                : td == typeof(short) || td == typeof(ushort) ? 2 : 0;
            if (width == 0)
                throw new Exception("DBreeze.Transaction.ObjectGetNewIdentity: not acceptable identity type. (Only (long,ulong,int,uint,short,ushort))");

            if (seed < 1)
                seed = 1;

            GetWriteTableForCurrentOwner(tableName);
            addressOfIdentity = addressOfIdentity ?? new byte[] { 0 };

            byte[] btcnt = _ownedSorter.TryGetValueByKey(tableName, addressOfIdentity);

            if (btcnt == null)
                btcnt = this.Select<byte[], byte[]>(tableName, addressOfIdentity).Value;

            // The same address may already contain an uncommitted counter. A
            // narrower decoder would silently turn its prefix into a different ID.
            if (btcnt != null && btcnt.Length != width)
                throw new InvalidOperationException(
                    $"Identity in table '{tableName}' has {btcnt.Length} bytes. {td.Name} requires {width}.");

            if (td == typeof(long))
            {
                var ci = (btcnt == null) ? (long)seed : btcnt.To_Int64_BigEndian() + (long)seed;
                _ownedSorter.Insert<byte[], byte[]>(tableName, addressOfIdentity, ci.ToBytes());
                return (TIdentity)((object)ci);
            }
            else if (td == typeof(int))
            {
                var ci = (btcnt == null) ? (int)seed : btcnt.To_Int32_BigEndian() + (int)seed;
                _ownedSorter.Insert<byte[], byte[]>(tableName, addressOfIdentity, ci.ToBytes());
                return (TIdentity)((object)ci);
            }
            else if (td == typeof(ulong))
            {
                var ci = (btcnt == null) ? (ulong)seed : btcnt.To_UInt64_BigEndian() + (ulong)seed;
                _ownedSorter.Insert<byte[], byte[]>(tableName, addressOfIdentity, ci.ToBytes());
                return (TIdentity)((object)ci);
            }
            else if (td == typeof(uint))
            {
                var ci = (btcnt == null) ? (uint)seed : btcnt.To_UInt32_BigEndian() + (uint)seed;
                _ownedSorter.Insert<byte[], byte[]>(tableName, addressOfIdentity, ci.ToBytes());
                return (TIdentity)((object)ci);
            }
            else if (td == typeof(short))
            {
                var ci = (short)((btcnt == null) ? (short)seed : (btcnt.To_Int16_BigEndian() + (short)seed));
                _ownedSorter.Insert<byte[], byte[]>(tableName, addressOfIdentity, ci.ToBytes());
                return (TIdentity)((object)ci);
            }
            else // ushort
            {
                var ci = (ushort)((btcnt == null) ? (ushort)seed : (btcnt.To_UInt16_BigEndian() + (ushort)seed));
                _ownedSorter.Insert<byte[], byte[]>(tableName, addressOfIdentity, ci.ToBytes());
                return (TIdentity)((object)ci);
            }
        }

        /// <summary>
        /// Concept of the objects storage (read docu from 20170321)
        /// Insert/Updates entity and its secondary keys
        /// </summary>
        /// <typeparam name="TObject"></typeparam>
        /// <param name="tableName">Table name</param>
        /// <param name="toInsert">Configuration for the inserting object</param>
        /// <param name="speedUpdate">Set to true to increase update speed (table can consume more physical space)</param>
        /// <returns></returns>
        public DBreeze.Objects.DBreezeObjectInsertResult<TObject> ObjectInsert<TObject>(string tableName, DBreeze.Objects.DBreezeObject<TObject> toInsert, bool speedUpdate = false)
        {
            EnsureTransactionOwner();
            var indexes = toInsert?.Indexes;
            if (indexes == null || indexes.Count == 0)
                throw new Exception("DBreeze.Transaction.InsertObject: indexes are not supplied");

            var fields = PrepareObjectIndexes(indexes, out byte[] lookup);
            fields[0] = DataTypesConvertor.ConvertValue<TObject>(toInsert.Entity);
            var result = new Objects.DBreezeObjectInsertResult<TObject>();
            var table = GetWriteTableForCurrentOwner(tableName);

            // NewEntity promises a new disk key. A repeat in this batch must
            // still displace the earlier pending entry, including its indexes.
            byte[] previous;
            if (toInsert.NewEntity)
                _ownedSorter.TryGetPendingValue(tableName, lookup, out previous);
            else
                previous = toInsert.ptrToExisingEntity ?? ObjectAddress(tableName, table, lookup);

            List<byte[]> remove = null;
            List<byte[]> add = null;
            bool relocate = speedUpdate || toInsert.NewEntity || previous == null;
            byte[] oldBytes = null;
            if (previous != null)
            {
                var old = ReadObjectFields(table, previous, out oldBytes);
                if (!toInsert.NewEntity)
                {
                    if (toInsert.ptrToExisingEntity != null)
                        CheckObjectReference(tableName, table, previous, lookup, old);

                    result.OldEntityWasFound = true;
                    if (toInsert.IncludeOldEntityIntoResult)
                        result.OldEntity = DataTypesConvertor.ConvertBack<TObject>(old[0]);
                    old[0] = fields[0];
                    foreach (var field in fields)
                    {
                        if (field.Key == 0) continue;
                        if (old.TryGetValue(field.Key, out byte[] key))
                        {
                            if (key.AsSpan().SequenceEqual(field.Value)) continue;
                            if (OwnsObjectIndex(tableName, table, key, previous))
                                (remove ??= new List<byte[]>()).Add(key);
                        }
                        if (field.Value == null)
                            old.Remove(field.Key);
                        else
                        {
                            old[field.Key] = field.Value;
                            if (!relocate) (add ??= new List<byte[]>()).Add(field.Value);
                        }
                    }
                    // An omitted index is retained on ordinary updates. When
                    // moving the object, never reclaim an omitted foreign key.
                    if (relocate)
                    {
                        foreach (var field in old)
                            if (field.Key != 0 && !fields.ContainsKey(field.Key) &&
                                !OwnsObjectIndex(tableName, table, field.Value, previous))
                                old.Remove(field.Key);
                    }
                    fields = old;
                }
                else
                {
                    foreach (var field in old)
                        if (field.Key != 0 && (!fields.TryGetValue(field.Key, out var next) ||
                            !field.Value.AsSpan().SequenceEqual(next)) &&
                            OwnsObjectIndex(tableName, table, field.Value, previous))
                            (remove ??= new List<byte[]>()).Add(field.Value);
                }
            }

            // Null secondary components are removal requests, not stored keys.
            if (previous == null || toInsert.NewEntity)
                foreach (var field in fields)
                    if (field.Key != 0 && field.Value == null) fields.Remove(field.Key);

            byte[] bytes = fields.Encode_DICT_PROTO_UINT_BYTEARRAY();
            if (!relocate && oldBytes.AsSpan().SequenceEqual(bytes))
            {
                result.EntityWasInserted = false;
                return result;
            }

            // Publish the index delta only after the new data is available.
            byte[] address = InsertDataBlockWithFixedAddress(tableName, relocate ? null : previous, bytes);
            if (remove != null)
                foreach (var key in remove) _ownedSorter.Remove(tableName, key);
            if (relocate)
            {
                foreach (var field in fields)
                    if (field.Key != 0) _ownedSorter.Insert(tableName, field.Value, address);
            }
            else if (add != null)
                foreach (var key in add) _ownedSorter.Insert(tableName, key, address);

            if (speedUpdate) _ownedSorter.TablesWithOverwriteIsNotAllowed(tableName);
            // The sorter borrows its values until Flush. The caller owns the
            // returned byte array and may reuse it immediately.
            result.PtrToObject = (byte[])address.Clone();
            return result;
        }

        private static Dictionary<uint, byte[]> PrepareObjectIndexes(
            IList<Objects.DBreezeIndex> indexes, out byte[] lookup)
        {
            Objects.DBreezeIndex primary = null;
            foreach (var index in indexes)
            {
                if (index == null) throw new ArgumentException("Missing object index.", nameof(indexes));
                if (!index.PrimaryIndex) continue;
                if (primary != null)
                    throw new Exception("DBreeze.Transaction.ObjectInsert: primary index can be defined only once");
                primary = index;
            }

            // Preserve the serialized field order: entity, primary, suffixed,
            // then independent indexes, stable within each group.
            var fields = new Dictionary<uint, byte[]>(indexes.Count + 1) { [0] = null };
            lookup = null;
            if (primary != null)
            {
                lookup = primary.FormIndex(null);
                if (lookup == null) throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.KEY_CANT_BE_NULL);
                fields.Add(primary.IndexNumber, lookup);
            }
            for (int pass = 0; pass < 2; pass++)
            {
                foreach (var index in indexes)
                {
                    if (index.PrimaryIndex || index.AddPrimaryToTheEnd != (pass == 0)) continue;
                    if (index.AddPrimaryToTheEnd && primary == null)
                        throw new Exception("DBreeze.Transaction.ObjectInsert: primary index has to be supplied");
                    byte[] key = index.FormIndex(index.AddPrimaryToTheEnd ? lookup : null);
                    if (!fields.TryAdd(index.IndexNumber, key))
                        throw new Exception("DBreeze.Transaction.ObjectInsert: index definition is duplicated");
                    lookup ??= key;
                }
            }
            if (lookup == null)
                throw new Exception("DBreeze.Transaction.ObjectInsert: Not supplied index helping to grab entity");
            return fields;
        }

        private byte[] ObjectAddress(string name, LTrie table, byte[] key)
        {
            if (_ownedSorter.TryGetPendingValue(name, key, out byte[] pending)) return pending;
            // Pending keys have already been checked. Until the first index
            // write the committed root still describes all other keys, even
            // after writing new object data. The blocks use the writer below.
            ITrieRootNode root = null;
            if (!table.IndexTreeIsModified)
                GetReadTableFromBuffer(name, out root, true);
            var row = table.GetKey(ref key, root, false);
            if (!row.Exists) return null;
            byte[] value = row.Value;
            if (value == null || value.Length < 16)
                throw new InvalidOperationException("Object index has no fixed address.");
            return value.Length == 16 ? value : value.AsSpan(0, 16).ToArray();
        }

        private bool OwnsObjectIndex(string name, LTrie table, byte[] key, byte[] address) =>
            address.AsSpan().SequenceEqual(ObjectAddress(name, table, key));

        private void CheckObjectReference(string name, LTrie table, byte[] address, byte[] lookup,
            Dictionary<uint, byte[]> old)
        {
            // A wrapper is a snapshot. Re-read the current block and check the
            // previous key before accepting a rename or updating a moved object.
            if (!old.TryGetValue(lookup[0], out byte[] original) ||
                !OwnsObjectIndex(name, table, original, address) ||
                (!original.AsSpan().SequenceEqual(lookup) && ObjectAddress(name, table, lookup) != null))
                throw new InvalidOperationException("The object index no longer identifies this address.");
        }

        private static Dictionary<uint, byte[]> ReadObjectFields(LTrie table, byte[] address, out byte[] bytes)
        {
            // Both levels of the fixed address must use the writer's view.
            byte[] descriptor = table.SelectDataBlock(ref address, false);
            bytes = table.SelectDataBlock(ref descriptor, false);
            var fields = new Dictionary<uint, byte[]>();
            Biser.Decode_DICT_PROTO_UINT_BYTEARRAY(bytes, fields);
            if (!fields.ContainsKey(0))
                throw new InvalidOperationException("Object data is missing.");
            return fields;
        }

        /// <summary>
        /// Concept of the objects storage (read docu from 20170321)
        /// Removes entity and its keys
        /// </summary>
        /// <param name="tableName">Table name</param>
        /// <param name="index">Any of formed index to lookup the entity for deletion</param>
        /// <param name="speedUpdate">Aet to true to increase update speed (table can consume more physical space)</param>
        public void ObjectRemove(string tableName, byte[] index, bool speedUpdate = false)
        {
            if (index == null) return;
            EnsureTransactionOwner();
            if (!transactionWriteTables.TryGetValue(tableName, out LTrie table))
            {
                // A remove on a missing table must not create it.
                if (GetReadTableFromBuffer(tableName, out _) == null) return;
                table = GetWriteTableForCurrentOwner(tableName);
            }
            byte[] address = ObjectAddress(tableName, table, index);
            if (address == null) return;
            var fields = ReadObjectFields(table, address, out _);
            // A shared secondary key may have been reassigned to another
            // object. Resolve all owners before changing the pending batch.
            foreach (var field in fields)
            {
                if (field.Key == 0 || field.Value.AsSpan().SequenceEqual(index)) continue;
                if (!OwnsObjectIndex(tableName, table, field.Value, address))
                    fields.Remove(field.Key);
            }
            foreach (var field in fields)
                if (field.Key != 0) _ownedSorter.Remove(tableName, field.Value);
            if (speedUpdate) _ownedSorter.TablesWithOverwriteIsNotAllowed(tableName);
        }

        /// <summary>
        /// Concept of the objects storage (read docu from 20170321).
        /// Gets object directly if available its fixed address in the file, can be useful for the indexes stored in different from the object table.
        /// Returns DBreezeObject, to get entity use property.Entity. If returns null, then such entity doesn't exist.
        /// </summary>
        /// <typeparam name="TVal"></typeparam>
        /// <param name="tableName">name of the table</param>
        /// <param name="address">fixed address in the file</param>
        /// <returns></returns>
        public DBreeze.Objects.DBreezeObject<TVal> ObjectGetByFixedAddress<TVal>(string tableName, byte[] address)
        {
            if (address == null)
                return null;

            var ret = new Objects.DBreezeObject<TVal>();

            ret.ptrToExisingEntity = address;
            ITrieRootNode readRoot = null;
            LTrie table = GetReadTableFromBuffer(tableName, out readRoot);

            if (table == null)
                return null;

            address = table.SelectDataBlock(ref address, !(readRoot == null));
            Dictionary<uint, byte[]> d = new Dictionary<uint, byte[]>();
            ret.ExisingEntity = table.SelectDataBlock(ref address, !(readRoot == null));
            Biser.Decode_DICT_PROTO_UINT_BYTEARRAY(ret.ExisingEntity, d);
            if (d == null || d.Count < 1)
                return null;
            ret.Entity = DataTypesConvertor.ConvertBack<TVal>(d[0]);
            return ret;
        }


        /// <summary>
        /// Inserts or updates the key
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="key"></param>
        /// <param name="value"></param>
        public void Insert<TKey, TValue>(string tableName, TKey key, TValue value)
        {
            byte[] refToInsertedValue = null;
            bool WasUpdated = false;
            this.Insert(tableName, key, value, out refToInsertedValue, out WasUpdated, false);
        }

        /// <summary>
        /// Inserts or updates the key
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="key"></param>
        /// <param name="value"></param>
        /// <param name="refToInsertedValue">returns ptr in the file to the value and key (always 8 bytes)</param>
        public void Insert<TKey, TValue>(string tableName, TKey key, TValue value, out byte[] refToInsertedValue)
        {
            refToInsertedValue = null;
            bool WasUpdated = false;
            this.Insert(tableName, key, value, out refToInsertedValue, out WasUpdated, false);

            //refToInsertedValue = null;
            //LTrie table = GetWriteTableFromBuffer(tableName);
            
            ////Special check of null of nulls is integrated inside of the convertor
            ////For keys and values different convertors.


            ////DBreeze.Test.TestStatic.StartCounter("KEYS COMPUTE");

            //byte[] btKey = DataTypesConvertor.ConvertKey<TKey>(key);
            //byte[] btValue = DataTypesConvertor.ConvertValue<TValue>(value);

            ////DBreeze.Test.TestStatic.StopCounter("KEYS COMPUTE");

            ////DBreeze.Test.TestStatic.StartCounter("VALUE ADD");
            //refToInsertedValue = table.Add(ref btKey, ref btValue);
            ////DBreeze.Test.TestStatic.StopCounter("VALUE ADD");
            //if (refToInsertedValue != null)
            //    refToInsertedValue = refToInsertedValue.EnlargeByteArray_BigEndian(8);
        }

        /// <summary>
        /// Inserts or updates the key
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="key"></param>
        /// <param name="value"></param>
        /// <param name="refToInsertedValue">returns ptr in the file to the value and key (always 8 bytes)</param>
        /// <param name="WasUpdated">indicates that key we insert, already existed in the system and was updated</param>
        public void Insert<TKey, TValue>(string tableName, TKey key, TValue value, out byte[] refToInsertedValue, out bool WasUpdated)
        {
            this.Insert(tableName, key, value, out refToInsertedValue, out WasUpdated,false);
        }

        /// <summary>
        /// Inserts or updates the key
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="key"></param>
        /// <param name="value"></param>
        /// <param name="refToInsertedValue">returns ptr in the file to the value and key (always 8 bytes)</param>
        /// <param name="WasUpdated">indicates that key we insert, already existed in the system and was updated</param>
        /// <param name="dontUpdateIfExists">When true - if value exists, we dont update it. If WasUpdated = true then value exists, if false - we have inserted new one</param>
        public void Insert<TKey, TValue>(string tableName, TKey key, TValue value, out byte[] refToInsertedValue, out bool WasUpdated, bool dontUpdateIfExists)
        {
            refToInsertedValue = null;
            WasUpdated = false;
            if (key is null)
                ThrowNullWriteKey();

            LTrie table = GetWriteTableFromBuffer(tableName);
            byte[] btKey = DataTypesConvertor.ConvertKey<TKey>(key);
            byte[] btValue = DataTypesConvertor.ConvertValue<TValue>(value);

            //DBreeze.Test.TestStatic.StopCounter("KEYS COMPUTE");

            //DBreeze.Test.TestStatic.StartCounter("VALUE ADD");
            refToInsertedValue = table.Add(ref btKey, ref btValue, out WasUpdated, dontUpdateIfExists);
            //DBreeze.Test.TestStatic.StopCounter("VALUE ADD");
            if (refToInsertedValue != null)
                refToInsertedValue = refToInsertedValue.EnlargeByteArray_BigEndian(8);
        }


        /// <summary>
        /// <para>Disables in-place updates of values, including InsertPart, trie nodes and dynamic blocks.</para>
        /// <para>Applies to this table until the transaction is disposed. Commit and Rollback retain the setting.</para>
        /// </summary>
        /// <param name="tableName">Name of the table to configure.</param>
        public void Technical_SetTable_OverwriteIsNotAllowed(string tableName)
        {
            GetWriteTableFromBuffer(tableName).DisableOverwrite();
        }

        ///// <summary>
        ///// <para>Default value is taken from database global configuration and may be overriden by AlternativeDiskFlushBehaviour.</para>
        ///// <para>This method gives us ability to override it again.</para>
        ///// <para>Use it before modification operations.</para>
        ///// <para>Available only for master table. Has sense only if table will be modified inside of transaction</para>
        ///// </summary>
        ///// <param name="tableName"></param>
        ///// <param name="diskFlushBehaviour"></param>
        //public void Technical_SetTable_DiskFlushBehaviour(string tableName, DBreezeConfiguration.eDiskFlush diskFlushBehaviour)
        //{            
        //    LTrie table = GetWriteTableFromBuffer(tableName);
        //    table.Storage.TrieSettings.DiskFlushBehaviour = diskFlushBehaviour;
        //}


        /// <summary>
        /// Inserts or updates the key value starting from startIndex.
        /// <para>If there were no value before, value byte[] array till startindex wll be filled with byte[] {0}</para>
        /// <para>If value is smaller then startIndex, value will be expanded.</para>
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="key"></param>
        /// <param name="value"></param>
        /// <param name="startIndex"></param>
        public void InsertPart<TKey, TValue>(string tableName, TKey key, TValue value, uint startIndex)
        {
            byte[] refToInsertedValue = null;
            this.InsertPart(tableName, key, value, startIndex, out refToInsertedValue);
        }


        /// <summary>
        /// Inserts or updates the key value starting from startIndex.
        /// <para>If there were no value before, value byte[] array till startindex wll be filled with byte[] {0}</para>
        /// <para>If value is smaller then startIndex, value will be expanded.</para>
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="key"></param>
        /// <param name="value"></param>
        /// <param name="startIndex"></param>
        /// <param name="refToInsertedValue">returns ptr in the file to the value and key (always 8 bytes)</param> 
        public void InsertPart<TKey, TValue>(string tableName, TKey key, TValue value, uint startIndex, out byte[] refToInsertedValue)
        {
            refToInsertedValue = null;
            bool WasUpdated = false;
            this.InsertPart(tableName, key, value, startIndex, out refToInsertedValue, out WasUpdated);
            //refToInsertedValue = null;
            //LTrie table = GetWriteTableFromBuffer(tableName);

            ////Special check of null of nulls is integrated inside of the convertor
            ////For keys and values different convertors.

            //byte[] btKey = DataTypesConvertor.ConvertKey<TKey>(key);
            //byte[] btValue = DataTypesConvertor.ConvertValue<TValue>(value);

            //long valueStartPtr = -1;
            //refToInsertedValue = table.AddPartially(ref btKey, ref btValue, startIndex, out valueStartPtr);

            //if (refToInsertedValue != null)
            //    refToInsertedValue = refToInsertedValue.EnlargeByteArray_BigEndian(8);
        }


        /// <summary>
        /// Inserts or updates the key value starting from startIndex.
        /// <para>If there were no value before, value byte[] array till startindex wll be filled with byte[] {0}</para>
        /// <para>If value is smaller then startIndex, value will be expanded.</para>
        /// <para>Second generic parameter represents datatype of the inserting parameter in the middle of the value</para>
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="key"></param>
        /// <param name="value"></param>
        /// <param name="startIndex"></param>
        /// <param name="refToInsertedValue">returns ptr in the file to the value and key (always 8 bytes)</param> 
        /// <param name="WasUpdated">indicates that key we insert, already existed in the system and was updated</param> 
        public void InsertPart<TKey, TValue>(string tableName, TKey key, TValue value, uint startIndex, out byte[] refToInsertedValue, out bool WasUpdated)
        {
            refToInsertedValue = null;
            if (key is null)
                ThrowNullWriteKey();

            LTrie table = GetWriteTableFromBuffer(tableName);
            byte[] btKey = DataTypesConvertor.ConvertKey<TKey>(key);
            byte[] btValue = DataTypesConvertor.ConvertValue<TValue>(value);

            long valueStartPtr = -1;
            refToInsertedValue = table.AddPartially(ref btKey, ref btValue, startIndex, out valueStartPtr,out WasUpdated);

            if (refToInsertedValue != null)
                refToInsertedValue = refToInsertedValue.EnlargeByteArray_BigEndian(8);
        }



        /// <summary>
        /// Will create internal table if it doesn't exist and return it.
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="key"></param>
        /// <param name="tableIndex"></param>
        /// <returns></returns>
        public NestedTable InsertTable<TKey>(string tableName, TKey key, uint tableIndex)
        {
            EnsureTransactionOwner();
            if (!LTrie.TryGetNestedTableOffset(tableIndex, out _))
                throw LTrie.InvalidNestedTableIndex(tableIndex);

            // Validate the encoded key before reserving a writer or flushing its branch.
            byte[] btKey = DataTypesConvertor.ConvertKey<TKey>(key);
            LTrie.ValidateNestedTableWriteKey(btKey);
            LTrie table = GetWriteTableForCurrentOwner(tableName);

            LTrieRow row = table.GetKey(ref btKey, null, true);
                        
            var nt = table.GetTable(row,ref btKey, tableIndex, null, true, false); //<-masterTrie argument equals to null in case if it is a first level of nested tables
            nt.ReadLifetime = ReadLifetime;
            nt.ValuesLazyLoadingIsOn = this._valuesLazyLoadingIsOn;
            
            return nt;

            //return table.InsertTable(btKey, tableIndex,null); //<-masterTrie argument equals to null in case if it is a first level of nested tables

        }

        /// <summary>
        /// If internal table doesn't exist will not create it but must always return 
        /// NestedTable, which will be internally marked as absent. 
        /// In this case all Add/Remove operations will have to throw exception and
        /// Select operations will return their default values
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="key"></param>
        /// <param name="tableIndex"></param>
        /// <returns></returns>
        public NestedTable SelectTable<TKey>(string tableName, TKey key, uint tableIndex)
        {
            if (!LTrie.TryGetNestedTableOffset(tableIndex, out _))
            {
                _transactionUnit.EnsureActive();
                return new NestedTable(null, false, false) { ReadLifetime = ReadLifetime };
            }

            ITrieRootNode readRoot = null;
            LTrie table = GetReadTableFromBuffer(tableName, out readRoot);

            if (table == null)
            {
                return new NestedTable(null, false, false) { ReadLifetime = ReadLifetime };
                //return new NestedTableInternal(false, null, 0, false, 0, false); 
            }
            else
            {
                byte[] btKey = DataTypesConvertor.ConvertKey<TKey>(key);

                LTrieRow row = table.GetKey(ref btKey, readRoot, true);

                /*
                 * !(readRoot == null) means 
                 * (readRoot == null) ? WRITING TABLE TRANSACTION, doesn't use cache for getting value : READING TABLE TRANSACTION, always uses value via cache
                 */
                var nt = table.GetTable(row, ref btKey, tableIndex, null, false, !(readRoot == null));
                nt.ReadLifetime = ReadLifetime;
                nt.ValuesLazyLoadingIsOn = this._valuesLazyLoadingIsOn;
                return nt;

            }

            //return null;
        }


        #endregion

        #region "Insert Specific Structures"

        /// <summary>
        /// Inserts a dictionary into master-table row.
        /// <para></para>
        /// Actually creates a new table inside of master table row and handles it like table with TDictionaryKey key any TDictionaryValue value.
        /// <para></para>
        /// If new Dictionary is supplied then non-existing keys in supplied DB will be removed from db
        /// <para>new values will be inserted, changed values will be updated</para>
        /// <para>To get dictionary use SelectDictionary</para>
        /// </summary>
        /// <typeparam name="TTableKey"></typeparam>
        /// <typeparam name="TDictionaryKey"></typeparam>
        /// <typeparam name="TDictionaryValue"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="key"></param>
        /// <param name="value"></param>
        /// <param name="tableIndex"></param>
        /// <param name="withValuesRemove">if true, then values which are not in supplied dictionary will be removed from db, otherwise only appended and updated</param>
        public void InsertDictionary<TTableKey, TDictionaryKey, TDictionaryValue>(string tableName, TTableKey key, Dictionary<TDictionaryKey, TDictionaryValue> value, uint tableIndex,bool withValuesRemove)
        {
            using var subTable = this.InsertTable(tableName, key, tableIndex);

            if (withValuesRemove)
            {
                IEqualityComparer<TDictionaryKey> defaultComparer = EqualityComparer<TDictionaryKey>.Default;
                HashSet<TDictionaryKey> defaultKeys = ReferenceEquals(value.Comparer, defaultComparer)
                    ? null
                    : new HashSet<TDictionaryKey>(value.Keys, defaultComparer);
                List<TDictionaryKey> keysToRemove = subTable
                    .SelectForward<TDictionaryKey, TDictionaryValue>()
                    .Where(c => defaultKeys == null
                        ? !value.ContainsKey(c.Key)
                        : !defaultKeys.Contains(c.Key))
                    .Select(c => c.Key)
                    .ToList();

                foreach (var row in keysToRemove)
                {
                    subTable.RemoveKey<TDictionaryKey>(row);
                }
            }

            foreach (var row in value)
            {
                subTable.Insert(row.Key, row.Value);
            }
        }

        /// <summary>
        /// Inserts a dictionary into master-table
        /// </summary>
        /// <typeparam name="TDictionaryKey"></typeparam>
        /// <typeparam name="TDictionaryValue"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="value"></param>
        /// <param name="withValuesRemove">if true, then values which are not in supplied dictionary will be removed from db, otherwise only appended and updated</param>
        public void InsertDictionary<TDictionaryKey, TDictionaryValue>(string tableName, Dictionary<TDictionaryKey, TDictionaryValue> value, bool withValuesRemove)
        {
            //var subTable = this.InsertTable(tableName, key, tableIndex);

            if (withValuesRemove)
            {
                IEqualityComparer<TDictionaryKey> defaultComparer = EqualityComparer<TDictionaryKey>.Default;
                HashSet<TDictionaryKey> defaultKeys = ReferenceEquals(value.Comparer, defaultComparer)
                    ? null
                    : new HashSet<TDictionaryKey>(value.Keys, defaultComparer);
                List<TDictionaryKey> keysToRemove = this
                    .SelectForward<TDictionaryKey, TDictionaryValue>(tableName)
                    .Where(c => defaultKeys == null
                        ? !value.ContainsKey(c.Key)
                        : !defaultKeys.Contains(c.Key))
                    .Select(c => c.Key)
                    .ToList();

                foreach (var row in keysToRemove)
                {
                    this.RemoveKey<TDictionaryKey>(tableName, row);
                }
            }

            foreach (var row in value)
            {
                this.Insert(tableName, row.Key, row.Value);
                // subTable.Insert(row.Key, row.Value);
            }
        }

        /// <summary>
        /// Selects complete table from master-table row nested table, by row nested-table index as Dictionary.
        /// </summary>
        /// <typeparam name="TTableKey"></typeparam>
        /// <typeparam name="TDictionaryKey"></typeparam>
        /// <typeparam name="TDictionaryValue"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="key"></param>
        /// <param name="tableIndex"></param>
        /// <returns></returns>
        public Dictionary<TDictionaryKey, TDictionaryValue> SelectDictionary<TTableKey, TDictionaryKey, TDictionaryValue>(string tableName, TTableKey key, uint tableIndex)
        {
            using var subTable = SelectTable(tableName, key, tableIndex);
            return subTable.SelectDictionary<TDictionaryKey, TDictionaryValue>();
        }


        /// <summary>
        /// Selects complete master-table as Dictionary
        /// </summary>
        /// <typeparam name="TDictionaryKey"></typeparam>
        /// <typeparam name="TDictionaryValue"></typeparam>
        /// <param name="tableName"></param>
        /// <returns></returns>
        public Dictionary<TDictionaryKey, TDictionaryValue> SelectDictionary<TDictionaryKey, TDictionaryValue>(string tableName)
        {
            Dictionary<TDictionaryKey, TDictionaryValue> output = new Dictionary<TDictionaryKey, TDictionaryValue>();
            foreach (var row in this.SelectForward<TDictionaryKey, TDictionaryValue>(tableName))
            {
                output.Add(row.Key, row.Value);
            }
            return output;
        }

        /// <summary>
        /// Inserts a HashSet (unique list of Keys) into master-table row.
        /// <para></para>
        /// Actually creates a new table inside of master table row and handles it like table with THashSetKey key any byte[] == null value.
        /// <para></para>
        /// If new HashSet is supplied then non-existing keys in supplied DB will be removed from db (withValuesRemove=true)
        /// <para>new values will be inserted, changed values will be updated</para>
        /// <para>To get HashSet use SelectHashSet</para>
        /// </summary>
        /// <typeparam name="TTableKey"></typeparam>
        /// <typeparam name="THashSetKey"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="key"></param>
        /// <param name="value"></param>
        /// <param name="tableIndex"></param>
        /// <param name="withValuesRemove">if true, then values which are not in supplied HashSet will be removed from db, otherwise only appended and updated</param>
        public void InsertHashSet<TTableKey, THashSetKey>(string tableName, TTableKey key, HashSet<THashSetKey> value, uint tableIndex, bool withValuesRemove)
        {
            using var subTable = this.InsertTable(tableName, key, tableIndex);

            if (withValuesRemove)
            {
                HashSet<THashSetKey> defaultKeys = ReferenceEquals(value.Comparer, EqualityComparer<THashSetKey>.Default)
                    ? value
                    : new HashSet<THashSetKey>(value, EqualityComparer<THashSetKey>.Default);
                List<THashSetKey> keysToRemove = subTable
                    .SelectForward<THashSetKey, byte[]>()
                    .Where(c => !defaultKeys.Contains(c.Key))
                    .Select(c => c.Key)
                    .ToList();

                foreach (var row in keysToRemove)
                {
                    subTable.RemoveKey<THashSetKey>(row);
                }
            }

            foreach (var row in value)
            {
                subTable.Insert<THashSetKey, byte[]>(row, null);
            }
        }

        /// <summary>
        /// Inserts a HashSet (unique list of Keys) into master-table itself
        /// </summary>
        /// <typeparam name="TTableKey"></typeparam>
        /// <typeparam name="THashSetKey"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="value"></param>
        /// <param name="withValuesRemove">if true, then values which are not in supplied HashSet will be removed from db, otherwise only appended and updated</param>
        public void InsertHashSet<THashSetKey>(string tableName, HashSet<THashSetKey> value, bool withValuesRemove)
        {
           
            if (withValuesRemove)
            {
                HashSet<THashSetKey> defaultKeys = ReferenceEquals(value.Comparer, EqualityComparer<THashSetKey>.Default)
                    ? value
                    : new HashSet<THashSetKey>(value, EqualityComparer<THashSetKey>.Default);
                List<THashSetKey> keysToRemove = this
                    .SelectForward<THashSetKey, byte[]>(tableName)
                    .Where(c => !defaultKeys.Contains(c.Key))
                    .Select(c => c.Key)
                    .ToList();

                foreach (var row in keysToRemove)
                {
                    this.RemoveKey<THashSetKey>(tableName,row);
                }
            }

            foreach (var row in value)
            {
                this.Insert<THashSetKey, byte[]>(tableName,row, null);
            }
        }

        /// <summary>
        /// Selects complete table from master-table row nested table, by row nested-table index as HashSet (unique list of Keys).
        /// </summary>
        /// <typeparam name="TTableKey"></typeparam>
        /// <typeparam name="THashSetKey"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="key"></param>
        /// <param name="tableIndex"></param>
        /// <returns></returns>
        public HashSet<THashSetKey> SelectHashSet<TTableKey, THashSetKey>(string tableName, TTableKey key, uint tableIndex)
        {
            using var subTable = SelectTable(tableName, key, tableIndex);
            return subTable.SelectHashSet<THashSetKey>();
        }

        /// <summary>
        /// Selects complete master-table as a HashSet into memory
        /// </summary>
        /// <typeparam name="THashSetKey"></typeparam>
        /// <param name="tableName"></param>
        /// <returns></returns>
        public HashSet<THashSetKey> SelectHashSet<THashSetKey>(string tableName)
        {
            HashSet<THashSetKey> output = new HashSet<THashSetKey>();
            foreach (var row in this.SelectForward<THashSetKey, byte[]>(tableName))
            {
                output.Add(row.Key);
            }
            return output;
        }

        #endregion

        #region "Count Max Min"

        /// <summary>
        /// Returns records quantity inside of the the table
        /// </summary>
        /// <param name="tableName"></param>
        /// <returns></returns>
        public ulong Count(string tableName)
        {
            ITrieRootNode readRoot = null;
            LTrie table = GetReadTableFromBuffer(tableName, out readRoot);

            if (table == null)
            {
                return 0;
            }
            else
            {
                return table.Count(readRoot);
            }
        }

        /// <summary>
        /// Returns row with the maximal key.
        /// <para>Always check row.Exists property</para>
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tableName"></param>
        /// <returns></returns>
        public Row<TKey, TValue> Max<TKey, TValue>(string tableName)
        {
            ITrieRootNode readRoot = null;

            LTrie table = GetReadTableFromBuffer(tableName, out readRoot);

            if (table == null)
            {
                return new Row<TKey, TValue>(null, null, false, ReadLifetime);
                //return new Row<TKey, TValue>(null, null, false, null,true);
            }
            else
            {                
                LTrieRow row = table.IterateBackwardForMaximal(readRoot, false);
                /*
                 * !(readRoot == null) means 
                 * (readRoot == null) ? WRITING TABLE TRANSACTION, doesn't use cache for getting value : READING TABLE TRANSACTION, always uses value via cache
                 */

                return new Row<TKey, TValue>(row, null, !(readRoot == null), ReadLifetime);
                //return new Row<TKey, TValue>(row._root, row.LinkToValue, row.Exists, row.Key, !(readRoot == null));
                
            }
        }

        /// <summary>
        /// Returns row with the minimal key.
        /// <para>Always check row.Exists property</para>
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tableName"></param>
        /// <returns></returns>
        public Row<TKey, TValue> Min<TKey, TValue>(string tableName)
        {
            ITrieRootNode readRoot = null;
            LTrie table = GetReadTableFromBuffer(tableName, out readRoot);

            if (table == null)
            {
                return new Row<TKey, TValue>(null, null, false, ReadLifetime);
                //return new Row<TKey, TValue>(null, null, false, null, true);
            }
            else
            {
                LTrieRow row = table.IterateForwardForMinimal(readRoot, false);
                /*
                 * !(readRoot == null) means 
                 * (readRoot == null) ? WRITING TABLE TRANSACTION, doesn't use cache for getting value : READING TABLE TRANSACTION, always uses value via cache
                 */

                return new Row<TKey, TValue>(row, null, !(readRoot == null), ReadLifetime);
                //return new Row<TKey, TValue>(row._root, row.LinkToValue, row.Exists, row.Key, !(readRoot == null));

            }
        }

        #endregion

        #region "Insert for text search"

        /// <summary>
        /// Inserts/Updates searchable words per external documentID. Automatically removes disappeared words and add new words - smart update of changed words)
        /// </summary>
        /// <param name="tableName">Real DBreeze table name, used to store text index for the group of documents. Must be added to tran.SynchronizeTables by programmer.</param>
        /// <param name="documentId">External document id, it will be returned after executing TextSearch.block.GetDocumentIDs</param>        
        /// <param name="containsWords">Space separated words, which will be stored using "contains" logic.</param>
        /// <param name="fullMatchWords">Space separated words, which will be stored using "full-match" logic (they can be also search via contains words by StartsWith logic)</param>
        /// <param name="deferredIndexing"> Means that document will be indexed in parallel thread and possibly search functionality for the document
        /// will be available a bit later after commit. 
        /// It's good for the fast Commits while inserting relatively large searchables-set .
        /// Default value is false, means that searchables will be indexed together with Commit and will be available at the same time.</param>
        /// <param name="containsMinimalLength"> Minimal lenght of the word to be searched using "contains" logic. Default is 3. </param>        
        public void TextInsert(string tableName, byte[] documentId, string containsWords="", string fullMatchWords="", bool deferredIndexing=false, 
            int containsMinimalLength=3)
        {            
            if (tsh == null)
            {
                tsh = new TextSearchHandler(this);                
            }
                
            
            tsh.InsertDocumentText(this, tableName, documentId, containsWords, fullMatchWords, deferredIndexing, containsMinimalLength, 
                TextSearchHandler.eInsertMode.Insert);
        }

        /// <summary>
        /// Appends words to the searchable set of the external documentID
        /// </summary>
        /// <param name="tableName">Real DBreeze table name, used to store text index for the group of documents. Must be added to tran.SynchronizeTables by programmer.</param>
        /// <param name="documentId">External document id, it will be returned after executing TextSearch.block.GetDocumentIDs</param>      
        /// <param name="containsWords">Space separated words, which will be stored using "contains" logic.</param>
        /// <param name="fullMatchWords">Space separated words, which will be stored using "full-match" logic</param>
        /// <param name="deferredIndexing"> Means that document will be indexed in parallel thread and possible search will be available a bit later after commit. 
        /// It's good for the fast Commits while inserting relatively large searchables-set .
        /// Default value is false, means that searchables will be indexed together with Commit and will be available at the same time.</param>
        /// <param name="containsMinimalLength"> Minimal lenght of the word to be searched using "contains" logic. Default is 3. </param>         
        public void TextAppend(string tableName, byte[] documentId, string containsWords="", string fullMatchWords="", bool deferredIndexing = false, 
            int containsMinimalLength = 3, bool encryptedTable = false)
        {
            if (tsh == null)
            {
                tsh = new TextSearchHandler(this);                
            }

            tsh.InsertDocumentText(this, tableName, documentId, containsWords, fullMatchWords, deferredIndexing, containsMinimalLength, 
                TextSearchHandler.eInsertMode.Append);
        }

        /// <summary>
        /// Removes FULL-MATCH words from the searchable set of the external documentID 
        /// </summary>
        /// <param name="tableName">Real DBreeze table name, used to store text index for the group of documents. Must be added to tran.SynchronizeTables by programmer.</param>
        /// <param name="documentId">External document id, it will be returned after executing TextSearch.block.GetDocumentIDs</param>        
        /// <param name="fullMatchWords">Space separated words, which will be stored using "full-match" logic</param>
        /// <param name="deferredIndexing"> Means that document will be indexed in parallel thread and possible search will be available a bit later after commit. 
        /// It's good for the fast Commits while inserting relatively large searchables-set .
        /// Default value is false, means that searchables will be indexed together with Commit and will be available at the same time.</param>
        /// <param name="containsMinimalLength"> Minimal lenght of the word to be searched using "contains" logic. Default is 3. </param>        
        public void TextRemove(string tableName, byte[] documentId, string fullMatchWords, bool deferredIndexing = false, 
            int containsMinimalLength = 3)
        {
            if (tsh == null)
            {
                tsh = new TextSearchHandler(this);                
            }

            tsh.InsertDocumentText(this, tableName, documentId, "", fullMatchWords, deferredIndexing, containsMinimalLength, TextSearchHandler.eInsertMode.Remove);
        }

        /// <summary>
        /// Removes external documentID from the search index
        /// </summary>
        /// <param name="tableName">Real DBreeze table name, used to store text index for the group of documents. Must be added to tran.SynchronizeTables by programmer.</param>
        /// <param name="documentId">External document id, it will be returned after executing TextSearch.block.GetDocumentIDs</param>  
        /// <param name="deferredIndexing"> Means that document will be indexed in parallel thread and possible search will be available a bit later after commit. 
        /// It's good for the fast Commits while inserting relatively large searchables-set .
        /// Default value is false, means that searchables will be indexed together with Commit and will be available at the same time.</param>        
        public void TextRemoveAll(string tableName, byte[] documentId, bool deferredIndexing = false)
        {
            if (tsh == null)
            {
                tsh = new TextSearchHandler(this);                
            }

            //tsh.InsertDocumentText(this, tableName, documentId, String.Empty,String.Empty, deferredIndexing,3, TextSearchHandler.eInsertMode.Remove);
            tsh.InsertDocumentText(this, tableName, documentId, String.Empty, String.Empty, deferredIndexing, 3, TextSearchHandler.eInsertMode.Insert);
        }

        /// <summary>
        /// Returns existng searchables for the given documents external IDs
        /// </summary>
        /// <param name="tableName">Real DBreeze table name, used to store text index for the group of documents. Must be added to tran.SynchronizeTables by programmer.</param>
        /// <param name="documentIds"></param>        
        /// <returns></returns>
        public Dictionary<byte[],HashSet<string>> TextGetDocumentsSearchables(string tableName, HashSet<byte[]> documentIds)
        {
            if (tsh == null)
            {
                tsh = new TextSearchHandler(this);                
            }

            return tsh.GetDocumentsSearchables(this, tableName, documentIds);
        }


        /// <summary>
        /// Returns TextSearchTable (word aligned bitmap index manager for the search-index table). 
        /// Allows to make logical block based comparative operations.
        /// </summary>
        /// <param name="tableName">Real DBreeze table name, used to store text index for the group of documents. Must be added to tran.SynchronizeTables by programmer.</param>        
        /// <returns></returns>
        public TextSearchTable TextSearch(string tableName)
        {
            if (tsh == null)
            {
                tsh = new TextSearchHandler(this);               
            }

            TextSearchTable w = new TextSearchTable(this,tableName);            
            
            return w;
        }

        /// <summary>
        /// Migrates text search data from an old table to a new table with encryptor set in DBreezeConfiguration.TextConfiguration.
        /// Used for migrating un-encrypted search terms to encrypted storage.
        /// Document ID mappings are preserved (both internal and external IDs stay the same).
        /// <para>Usage example:</para>
        /// <para>using (var tran = engine.GetTransaction())</para>
        /// <para>{</para>
        /// <para>    tran.SynchronizeTables("OldTable", "NewTable");</para>  
        /// <para>    tran.Support_Migration_EncryptTextSearchTable("OldTable", "NewTable", encryptor);</para>
        /// <para>    tran.Commit();</para>
        /// <para>}</para>
        /// <para>engine.Scheme.DeleteTable("OldTable")</para>
        /// <para>engine.Scheme.RenameTable("OldTable","NewTable")</para>
        /// </summary>
        /// <param name="oldTableName">Source table name containing existing text search data</param>
        /// <param name="newTableName">Destination table name for the migrated data</param>        
        public void Support_Migration_EncryptTextSearchTable(
            string oldTableName, 
            string newTableName)
        {
            if (tsh == null)
            {
                tsh = new TextSearchHandler(this);               
            }

            tsh.MigrateTextSearchTableToEncrypted(oldTableName, newTableName);
        }

        #endregion

        #region "Select one key"


        /// <summary>
        /// Selects specified key from the table
        /// <para>Always check row.Exists property</para>
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="key"></param>
        /// <param name="AsReadVisibilityScope">Metters only for transactions where this table is in modification list
        /// <para>(by SynchronizeTables or just insert, remove.. any key modification command).</para>
        /// <para>If this parameter set to true, select will return key/value,</para>
        /// <para>like it was before transaction started (and parallel reading threds can see it).</para>
        /// </param>
        /// <returns></returns>
        public Row<TKey, TValue> Select<TKey, TValue>(string tableName, TKey key, bool AsReadVisibilityScope = false)
        {
            LTrie table = GetReadTableFromBuffer(tableName, out var readRoot, AsReadVisibilityScope,
                pointLookup: true, out bool writerPoint);
            if (table == null)
                return new Row<TKey, TValue>(null, null, false, ReadLifetime);

            byte[] btKey = DataTypesConvertor.ConvertKey<TKey>(key);
            // A clean writer may locate a key through committed nodes. Keep the writer's
            // view for deferred values and nested tables, including edits made after Select.
            LTrieRow row = writerPoint
                ? table.GetWriterKeyFromReadRoot(btKey, (LTrieRootNode)readRoot, _valuesLazyLoadingIsOn)
                : table.GetKey(ref btKey, readRoot, _valuesLazyLoadingIsOn);
            return new Row<TKey, TValue>(row, null, readRoot != null && !writerPoint, ReadLifetime);
        }

        /// <summary>
        /// Returns Row by supplying direct pointer to key/value in the file.
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="refToInsertedValue"></param>
        /// <returns></returns>
        public Row<TKey, TValue> SelectDirect<TKey, TValue>(string tableName, byte[] refToInsertedValue)
        {
            LTrie table = GetReadTableFromBuffer(tableName, out ITrieRootNode readRoot);
            if (table == null || refToInsertedValue == null)
                return new Row<TKey, TValue>(null, null, false, ReadLifetime);

            bool useCache = readRoot != null;
            var root = useCache ? (LTrieRootNode)readRoot : table.rn;
            var row = root.ReadDirect(refToInsertedValue, table.Storage.TrieSettings.POINTER_LENGTH,
                useCache, lazy: false);
            return new Row<TKey, TValue>(row, null, useCache, ReadLifetime);
        }


        #endregion

        #region "Fetch variations"

        /// <summary>
        /// 
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="AsReadVisibilityScope">Metters only for transactions where this table is in modification list
        /// <para>(by SynchronizeTables or just insert, remove.. any key modification command).</para>
        /// <para>If this parameter set to true, enumerator will return key/value,</para>
        /// <para>like they were, before transaction started (and parallel reading threds can see it).</para>
        /// </param>
        /// <returns></returns>
        public IEnumerable<Row<TKey, TValue>> SelectForward<TKey, TValue>(string tableName, bool AsReadVisibilityScope = false)
        {

            ITrieRootNode readRoot = null;
            LTrie table = GetReadTableFromBuffer(tableName, out readRoot, AsReadVisibilityScope);

            if (table == null)
            {
                //do nothing end of iteration                
            }
            else
            {
                //readRoot can be either filled or null
                //if null it means that write root will be used (READ_SYNCHRO) if filled - this root will be used
                foreach (var xrow in table.IterateForward(readRoot, this._valuesLazyLoadingIsOn))
                {
                    yield return new Row<TKey, TValue>(xrow, null, !(readRoot == null), ReadLifetime);
                    //yield return new Row<TKey, TValue>(xrow._root, xrow.LinkToValue, xrow.Exists, xrow.Key, !(readRoot == null));
                }
            }
        }


        /// <summary>
        /// Iterates table backward (ordered by key descending).
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="AsReadVisibilityScope">Metters only for transactions where this table is in modification list
        /// <para>(by SynchronizeTables or just insert, remove.. any key modification command).</para>
        /// <para>If this parameter set to true, enumerator will return key/value,</para>
        /// <para>like they were, before transaction started (and parallel reading threds can see it).</para>
        /// </param>
        /// <returns></returns>
        public IEnumerable<Row<TKey, TValue>> SelectBackward<TKey, TValue>(string tableName, bool AsReadVisibilityScope = false)
        {

            ITrieRootNode readRoot = null;
            LTrie table = GetReadTableFromBuffer(tableName, out readRoot, AsReadVisibilityScope);

            if (table == null)
            {
                //do nothing end of iteration                
            }
            else
            {   
                //readRoot can be either filled or null
                //if null it means that write root will be used (READ_SYNCHRO) if filled - this root will be used
                foreach (var xrow in table.IterateBackward(readRoot, this._valuesLazyLoadingIsOn))
                {
                    yield return new Row<TKey, TValue>(xrow, null, !(readRoot == null), ReadLifetime);
                    //yield return new Row<TKey, TValue>(xrow._root, xrow.LinkToValue, xrow.Exists, xrow.Key, !(readRoot == null));
                }
            }
        }


        /// <summary>
        /// Iterates table forward (ordered by key ascending). Starting from specified key
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="key"></param>
        /// <param name="includeStartFromKey">if start key will be included in the final result</param>
        /// <param name="AsReadVisibilityScope">Metters only for transactions where this table is in modification list
        /// <para>(by SynchronizeTables or just insert, remove.. any key modification command).</para>
        /// <para>If this parameter set to true, enumerator will return key/value,</para>
        /// <para>like they were, before transaction started (and parallel reading threds can see it).</para>
        /// </param>
        /// <returns></returns>
        public IEnumerable<Row<TKey, TValue>> SelectForwardStartFrom<TKey, TValue>(string tableName, TKey key, bool includeStartFromKey, bool AsReadVisibilityScope = false)
        {

            ITrieRootNode readRoot = null;
            LTrie table = GetReadTableFromBuffer(tableName, out readRoot, AsReadVisibilityScope);

            if (table == null)
            {
                //do nothing end of iteration                
            }
            else
            {                
                byte[] btKey = DataTypesConvertor.ConvertKey<TKey>(key);

                //readRoot can be either filled or null
                //if null it means that write root will be used (READ_SYNCHRO) if filled - this root will be used
                foreach (var xrow in table.IterateForwardStartFrom(btKey, includeStartFromKey, readRoot, this._valuesLazyLoadingIsOn))
                {
                    yield return new Row<TKey, TValue>(xrow, null, !(readRoot == null), ReadLifetime);
                    //yield return new Row<TKey, TValue>(xrow._root, xrow.LinkToValue, xrow.Exists, xrow.Key, !(readRoot == null));
                }
            }
        }

        /// <summary>
        /// Iterates table backward (ordered by key descending). Starting from specified key
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="key"></param>
        /// <param name="includeStartFromKey">if start key will be included in the final result</param>
        /// <param name="AsReadVisibilityScope">Metters only for transactions where this table is in modification list
        /// <para>(by SynchronizeTables or just insert, remove.. any key modification command).</para>
        /// <para>If this parameter set to true, enumerator will return key/value,</para>
        /// <para>like they were, before transaction started (and parallel reading threds can see it).</para>
        /// </param>
        /// <returns></returns>
        public IEnumerable<Row<TKey, TValue>> SelectBackwardStartFrom<TKey, TValue>(string tableName, TKey key, bool includeStartFromKey, bool AsReadVisibilityScope = false)
        {

            ITrieRootNode readRoot = null;
            LTrie table = GetReadTableFromBuffer(tableName, out readRoot, AsReadVisibilityScope);

            if (table == null)
            {
                //do nothing end of iteration                
            }
            else
            {                
                byte[] btKey = DataTypesConvertor.ConvertKey<TKey>(key);

                //readRoot can be either filled or null
                //if null it means that write root will be used (READ_SYNCHRO) if filled - this root will be used
                foreach (var xrow in table.IterateBackwardStartFrom(btKey, includeStartFromKey, readRoot, this._valuesLazyLoadingIsOn))
                {
                    yield return new Row<TKey, TValue>(xrow, null, !(readRoot == null), ReadLifetime);
                    //yield return new Row<TKey, TValue>(xrow._root, xrow.LinkToValue, xrow.Exists, xrow.Key, !(readRoot == null));
                }
            }
        }


        /// <summary>
        /// Iterates table forward (ordered by key ascending). Starting from specified StartKey up to specified StopKey
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="startKey"></param>
        /// <param name="includeStartKey">if start key will be included in the final result</param>
        /// <param name="stopKey"></param>
        /// <param name="includeStopKey">if stop key will be included in the final result</param>
        /// <param name="AsReadVisibilityScope">Metters only for transactions where this table is in modification list
        /// <para>(by SynchronizeTables or just insert, remove.. any key modification command).</para>
        /// <para>If this parameter set to true, enumerator will return key/value,</para>
        /// <para>like they were, before transaction started (and parallel reading threds can see it).</para>
        /// </param>
        /// <returns></returns>
        public IEnumerable<Row<TKey, TValue>> SelectForwardFromTo<TKey, TValue>(string tableName, TKey startKey, bool includeStartKey, TKey stopKey, bool includeStopKey, bool AsReadVisibilityScope = false)
        {

            ITrieRootNode readRoot = null;
            LTrie table = GetReadTableFromBuffer(tableName, out readRoot, AsReadVisibilityScope);

            if (table == null)
            {
                //do nothing end of iteration                
            }
            else
            {
                byte[] btStartKey = DataTypesConvertor.ConvertKey<TKey>(startKey);
                byte[] btStopKey = DataTypesConvertor.ConvertKey<TKey>(stopKey);

                //readRoot can be either filled or null
                //if null it means that write root will be used (READ_SYNCHRO) if filled - this root will be used
                foreach (var xrow in table.IterateForwardFromTo(btStartKey, btStopKey, includeStartKey, includeStopKey, readRoot, this._valuesLazyLoadingIsOn))
                {
                    yield return new Row<TKey, TValue>(xrow, null, !(readRoot == null), ReadLifetime);
                    //yield return new Row<TKey, TValue>(xrow._root, xrow.LinkToValue, xrow.Exists, xrow.Key, !(readRoot == null));
                }
            }
        }


        /// <summary>
        /// Iterates multiple tables forward (ordered by key ascending). Starting from specified StartKey up to specified StopKey,
        /// returning minimal values from different tables first. If several tables contain the same values they will be supplied in 
        /// order of supplied table names. Keys in all tables must have the same structure and of course length, otherwise exception
        /// will be thrown
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tables"></param>
        /// <param name="startKey"></param>
        /// <param name="includeStartKey"></param>
        /// <param name="stopKey"></param>
        /// <param name="includeStopKey"></param>
        /// <param name="AsReadVisibilityScope"></param>
        /// <returns></returns>
        public IEnumerable<Row<TKey, TValue>> Multi_SelectForwardFromTo<TKey, TValue>(HashSet<string> tables, TKey startKey, bool includeStartKey, TKey stopKey, bool includeStopKey, bool AsReadVisibilityScope = false)
        {
            return MultiSelectForwardFromToNet8<TKey, TValue>(tables, startKey, includeStartKey, stopKey, includeStopKey, AsReadVisibilityScope);
        }




        /// <summary>
        /// Iterates table forward (ordered by key ascending). Starting from specified StartKey up to specified StopKey
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="startKey"></param>
        /// <param name="includeStartKey">if start key will be included in the final result</param>
        /// <param name="stopKey"></param>
        /// <param name="includeStopKey">if stop key will be included in the final result</param>
        /// <param name="grabSomeLeadingRecords">helps to grab several leading records before statrKey</param>
        /// <param name="AsReadVisibilityScope">Metters only for transactions where this table is in modification list
        /// <para>(by SynchronizeTables or just insert, remove.. any key modification command).</para>
        /// <para>If this parameter set to true, enumerator will return key/value,</para>
        /// <para>like they were, before transaction started (and parallel reading threds can see it).</para>
        /// </param>
        /// <returns></returns>
        public IEnumerable<Row<TKey, TValue>> SelectForwardFromTo<TKey, TValue>(string tableName, TKey startKey, bool includeStartKey, TKey stopKey, bool includeStopKey, int grabSomeLeadingRecords, bool AsReadVisibilityScope = false)
        {

            ITrieRootNode readRoot = null;
            LTrie table = GetReadTableFromBuffer(tableName, out readRoot, AsReadVisibilityScope);

            if (table == null)
            {
                //do nothing end of iteration                
            }
            else
            {
                byte[] btStartKey = DataTypesConvertor.ConvertKey<TKey>(startKey);
                byte[] btStopKey = DataTypesConvertor.ConvertKey<TKey>(stopKey);

                if (grabSomeLeadingRecords > 0)
                {
                    Dictionary<int, LTrieRow> rRows = new Dictionary<int, LTrieRow>();
                    int j = 0;
                    foreach (var xrow in table.IterateBackwardStartFrom(btStartKey, false, readRoot, this._valuesLazyLoadingIsOn).Take(grabSomeLeadingRecords))
                    {
                        rRows.Add(j, xrow);
                        j++;
                    }

                    foreach (var xrow in rRows.OrderByDescending(r => r.Key))
                        yield return new Row<TKey, TValue>(xrow.Value, null, !(readRoot == null), ReadLifetime);
                }

                //readRoot can be either filled or null
                //if null it means that write root will be used (READ_SYNCHRO) if filled - this root will be used
                foreach (var xrow in table.IterateForwardFromTo(btStartKey, btStopKey, includeStartKey, includeStopKey, readRoot, this._valuesLazyLoadingIsOn))
                {
                    yield return new Row<TKey, TValue>(xrow, null, !(readRoot == null), ReadLifetime);
                    //yield return new Row<TKey, TValue>(xrow._root, xrow.LinkToValue, xrow.Exists, xrow.Key, !(readRoot == null));
                }
            }
        }


        /// <summary>
        /// Iterates table backward (ordered by key descending). Starting from specified StartKey down to specified StopKey.
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="startKey"></param>
        /// <param name="includeStartKey">if start key will be included in the final result</param>
        /// <param name="stopKey"></param>
        /// <param name="includeStopKey">if stop key will be included in the final result</param>
        /// <param name="AsReadVisibilityScope">Metters only for transactions where this table is in modification list
        /// <para>(by SynchronizeTables or just insert, remove.. any key modification command).</para>
        /// <para>If this parameter set to true, enumerator will return key/value,</para>
        /// <para>like they were, before transaction started (and parallel reading threds can see it).</para>
        /// </param>
        /// <returns></returns>
        public IEnumerable<Row<TKey, TValue>> SelectBackwardFromTo<TKey, TValue>(string tableName, TKey startKey, bool includeStartKey, TKey stopKey, bool includeStopKey, bool AsReadVisibilityScope = false)
        {

            ITrieRootNode readRoot = null;
            LTrie table = GetReadTableFromBuffer(tableName, out readRoot, AsReadVisibilityScope);

            if (table == null)
            {
                //do nothing end of iteration                
            }
            else
            {
                byte[] btStartKey = DataTypesConvertor.ConvertKey<TKey>(startKey);
                byte[] btStopKey = DataTypesConvertor.ConvertKey<TKey>(stopKey);

                //readRoot can be either filled or null
                //if null it means that write root will be used (READ_SYNCHRO) if filled - this root will be used
                foreach (var xrow in table.IterateBackwardFromTo(btStartKey, btStopKey, includeStartKey, includeStopKey, readRoot, this._valuesLazyLoadingIsOn))
                {
                    yield return new Row<TKey, TValue>(xrow, null, !(readRoot == null), ReadLifetime);
                    //yield return new Row<TKey, TValue>(xrow._root, xrow.LinkToValue, xrow.Exists, xrow.Key, !(readRoot == null));
                }
            }
        }


        /// <summary>
        /// Iterates multiple tables backward (ordered by key descending). Starting from specified StartKey down to specified StopKey,
        /// returning maximal values from different tables first. If several tables contain the same values they will be supplied in 
        /// order of the supplied table names. Keys in all tables must have the same structure and, of course, length, otherwise exception
        /// will be thrown.
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tables"></param>
        /// <param name="startKey"></param>
        /// <param name="includeStartKey"></param>
        /// <param name="stopKey"></param>
        /// <param name="includeStopKey"></param>
        /// <param name="AsReadVisibilityScope"></param>
        /// <returns></returns>
        public IEnumerable<Row<TKey, TValue>> Multi_SelectBackwardFromTo<TKey, TValue>(HashSet<string> tables, TKey startKey, bool includeStartKey, TKey stopKey, bool includeStopKey, bool AsReadVisibilityScope = false)
        {
            return MultiSelectBackwardFromToNet8<TKey, TValue>(tables, startKey, includeStartKey, stopKey, includeStopKey, AsReadVisibilityScope);
        }

        /// <summary>
        /// Iterates table backward (ordered by key descending). Starting from specified StartKey down to specified StopKey.
        /// Contains grabSomeLeadingRecords, that helps to grab several leading records before statrKey
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="startKey"></param>
        /// <param name="includeStartKey">if start key will be included in the final result</param>
        /// <param name="stopKey"></param>
        /// <param name="includeStopKey">if stop key will be included in the final result</param>
        /// <param name="grabSomeLeadingRecords">helps to grab several leading records before statrKey</param>
        /// <param name="AsReadVisibilityScope">Metters only for transactions where this table is in modification list
        /// <para>(by SynchronizeTables or just insert, remove.. any key modification command).</para>
        /// <para>If this parameter set to true, enumerator will return key/value,</para>
        /// <para>like they were, before transaction started (and parallel reading threds can see it).</para>
        /// </param>
        /// <returns></returns>
        public IEnumerable<Row<TKey, TValue>> SelectBackwardFromTo<TKey, TValue>(string tableName, TKey startKey, bool includeStartKey, TKey stopKey, bool includeStopKey, int grabSomeLeadingRecords, bool AsReadVisibilityScope = false)
        {

            ITrieRootNode readRoot = null;
            LTrie table = GetReadTableFromBuffer(tableName, out readRoot, AsReadVisibilityScope);

            if (table == null)
            {
                //do nothing end of iteration                
            }
            else
            {
                byte[] btStartKey = DataTypesConvertor.ConvertKey<TKey>(startKey);
                byte[] btStopKey = DataTypesConvertor.ConvertKey<TKey>(stopKey);

                if (grabSomeLeadingRecords > 0)
                {
                    Dictionary<int, LTrieRow> rRows = new Dictionary<int, LTrieRow>();
                    int j = 0;
                    foreach (var xrow in table.IterateForwardStartFrom(btStartKey, false, readRoot, this._valuesLazyLoadingIsOn).Take(grabSomeLeadingRecords))
                    {
                        rRows.Add(j, xrow);
                        j++;
                    }

                    foreach(var xrow in rRows.OrderByDescending(r=>r.Key))
                        yield return new Row<TKey, TValue>(xrow.Value, null, !(readRoot == null), ReadLifetime);
                }

                //readRoot can be either filled or null
                //if null it means that write root will be used (READ_SYNCHRO) if filled - this root will be used
                foreach (var xrow in table.IterateBackwardFromTo(btStartKey, btStopKey, includeStartKey, includeStopKey, readRoot, this._valuesLazyLoadingIsOn))
                {
                    yield return new Row<TKey, TValue>(xrow, null, !(readRoot == null), ReadLifetime);
                    //yield return new Row<TKey, TValue>(xrow._root, xrow.LinkToValue, xrow.Exists, xrow.Key, !(readRoot == null));
                }
            }
        }

        /// <summary>
        /// <para>Mostly can be used for string or byte[] keys</para>
        /// <para>Iterates table forward (ordered by key ascending). Starting and including specified key part (big-endian from byte[] point of view)</para>
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="startWithKeyPart"></param>
        /// <param name="AsReadVisibilityScope">Metters only for transactions where this table is in modification list
        /// <para>(by SynchronizeTables or just insert, remove.. any key modification command).</para>
        /// <para>If this parameter set to true, enumerator will return key/value,</para>
        /// <para>like they were, before transaction started (and parallel reading threds can see it).</para>
        /// </param>
        /// <returns></returns>
        public IEnumerable<Row<TKey, TValue>> SelectForwardStartsWith<TKey, TValue>(string tableName, TKey startWithKeyPart, bool AsReadVisibilityScope = false)
        {

            ITrieRootNode readRoot = null;
            LTrie table = GetReadTableFromBuffer(tableName, out readRoot, AsReadVisibilityScope);

            if (table == null)
            {
                //do nothing end of iteration                
            }
            else
            {
                byte[] btStartWithKeyPart = DataTypesConvertor.ConvertKey<TKey>(startWithKeyPart);

                //readRoot can be either filled or null
                //if null it means that write root will be used (READ_SYNCHRO) if filled - this root will be used
                foreach (var xrow in table.IterateForwardStartsWith(btStartWithKeyPart, readRoot, this._valuesLazyLoadingIsOn))
                {
                    yield return new Row<TKey, TValue>(xrow, null, !(readRoot == null), ReadLifetime);
                    //yield return new Row<TKey, TValue>(xrow._root, xrow.LinkToValue, xrow.Exists, xrow.Key, !(readRoot == null));
                }
            }
        }





        #region "Select Forward StartsWith ClosestToPrefix"
        
        /// <summary>
        /// <para>Mostly can be used for string or byte[] keys</para>
        /// <para>Iterates table forward (ordered by key ascending). Starting from the prefix or closest to the prefix part (big-endian from byte[] point of view)</para>
        /// <para>If we have in a table keys:</para>
        /// <para>"check"</para>
        /// <para>"sam"</para>
        /// <para>"slam"</para>
        /// <para>"slash"</para>
        /// <para>"what"</para>
        /// <para>our search prefix is "slap", we will get:</para>
        /// <para>"slam"</para>
        /// <para>"slash"</para>
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="startWithClosestPrefix"></param>
        /// <param name="AsReadVisibilityScope">Metters only for transactions where this table is in modification list
        /// <para>(by SynchronizeTables or just insert, remove.. any key modification command).</para>
        /// <para>If this parameter set to true, enumerator will return key/value,</para>
        /// <para>like they were, before transaction started (and parallel reading threds can see it).</para>
        /// </param>
        /// <returns></returns>
        public IEnumerable<Row<TKey, TValue>> SelectForwardStartsWithClosestToPrefix<TKey, TValue>(string tableName, TKey startWithClosestPrefix, bool AsReadVisibilityScope = false)
        {

            ITrieRootNode readRoot = null;
            LTrie table = GetReadTableFromBuffer(tableName, out readRoot, AsReadVisibilityScope);

            if (table == null)
            {
                //do nothing end of iteration                
            }
            else
            {
                byte[] btStartWithKeyPart = DataTypesConvertor.ConvertKey<TKey>(startWithClosestPrefix);

                //readRoot can be either filled or null
                //if null it means that write root will be used (READ_SYNCHRO) if filled - this root will be used
                foreach (var xrow in table.IterateForwardStartsWithClosestToPrefix(btStartWithKeyPart, readRoot, this._valuesLazyLoadingIsOn))
                {
                    yield return new Row<TKey, TValue>(xrow, null, !(readRoot == null), ReadLifetime);
                    //yield return new Row<TKey, TValue>(xrow._root, xrow.LinkToValue, xrow.Exists, xrow.Key, !(readRoot == null));
                }
            }
        }
        #endregion




        #region "Select Backward StartsWith ClosestToPrefix"
      
        /// <summary>
        /// <para>Mostly can be used for string or byte[] keys</para>
        /// <para>Iterates table backward (ordered by key descending). Starting from the prefix or closest to the prefix part (big-endian from byte[] point of view)</para>
        /// <para>If we have in a table keys:</para>
        /// <para>"check"</para>
        /// <para>"sam"</para>
        /// <para>"slam"</para>
        /// <para>"slash"</para>
        /// <para>"what"</para>
        /// <para>our search prefix is "slap", we will get:</para>
        /// <para>"slash"</para>
        /// <para>"slam"</para>
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="startWithClosestPrefix"></param>
        /// <param name="AsReadVisibilityScope">Metters only for transactions where this table is in modification list
        /// <para>(by SynchronizeTables or just insert, remove.. any key modification command).</para>
        /// <para>If this parameter set to true, enumerator will return key/value,</para>
        /// <para>like they were, before transaction started (and parallel reading threds can see it).</para>
        /// </param>
        /// <returns></returns>
        public IEnumerable<Row<TKey, TValue>> SelectBackwardStartsWithClosestToPrefix<TKey, TValue>(string tableName, TKey startWithClosestPrefix, bool AsReadVisibilityScope = false)
        {

            ITrieRootNode readRoot = null;
            LTrie table = GetReadTableFromBuffer(tableName, out readRoot, AsReadVisibilityScope);

            if (table == null)
            {
                //do nothing end of iteration                
            }
            else
            {
                byte[] btStartWithKeyPart = DataTypesConvertor.ConvertKey<TKey>(startWithClosestPrefix);

                //readRoot can be either filled or null
                //if null it means that write root will be used (READ_SYNCHRO) if filled - this root will be used
                foreach (var xrow in table.IterateBackwardStartsWithClosestToPrefix(btStartWithKeyPart, readRoot, this._valuesLazyLoadingIsOn))
                {
                    yield return new Row<TKey, TValue>(xrow, null, !(readRoot == null), ReadLifetime);
                    //yield return new Row<TKey, TValue>(xrow._root, xrow.LinkToValue, xrow.Exists, xrow.Key, !(readRoot == null));
                }
            }
        }
        #endregion



        

        /// <summary>
        /// <para>Mostly can be used for string or byte[] keys</para>
        /// <para>Iterates table backward (ordered by key descending). Starting and including specified key part (big-endian from byte[] point of view)</para>
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="startWithKeyPart"></param>
        /// <param name="AsReadVisibilityScope">Metters only for transactions where this table is in modification list
        /// <para>(by SynchronizeTables or just insert, remove.. any key modification command).</para>
        /// <para>If this parameter set to true, enumerator will return key/value,</para>
        /// <para>like they were, before transaction started (and parallel reading threds can see it).</para>
        /// </param>
        /// <returns></returns>
        public IEnumerable<Row<TKey, TValue>> SelectBackwardStartsWith<TKey, TValue>(string tableName, TKey startWithKeyPart, bool AsReadVisibilityScope = false)
        {

            ITrieRootNode readRoot = null;
            LTrie table = GetReadTableFromBuffer(tableName, out readRoot, AsReadVisibilityScope);

            if (table == null)
            {
                //do nothing end of iteration                
            }
            else
            {
                byte[] btStartWithKeyPart = DataTypesConvertor.ConvertKey<TKey>(startWithKeyPart);

                //readRoot can be either filled or null
                //if null it means that write root will be used (READ_SYNCHRO) if filled - this root will be used
                foreach (var xrow in table.IterateBackwardStartsWith(btStartWithKeyPart, readRoot, this._valuesLazyLoadingIsOn))
                {
                    yield return new Row<TKey, TValue>(xrow, null, !(readRoot == null), ReadLifetime);
                    //yield return new Row<TKey, TValue>(xrow._root, xrow.LinkToValue, xrow.Exists, xrow.Key, !(readRoot == null));
                }
            }
        }

        #endregion

        #region "Skip variations"


        /// <summary>
        /// Iterates table forward (ordered by key ascending), skipping from the first key specified quantity of records
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="skippingQuantity"></param>
        /// <param name="AsReadVisibilityScope">Metters only for transactions where this table is in modification list
        /// <para>(by SynchronizeTables or just insert, remove.. any key modification command).</para>
        /// <para>If this parameter set to true, enumerator will return key/value,</para>
        /// <para>like they were, before transaction started (and parallel reading threds can see it).</para>
        /// </param>
        /// <returns></returns>
        public IEnumerable<Row<TKey, TValue>> SelectForwardSkip<TKey, TValue>(string tableName, ulong skippingQuantity, bool AsReadVisibilityScope = false)
        {

            ITrieRootNode readRoot = null;
            LTrie table = GetReadTableFromBuffer(tableName, out readRoot, AsReadVisibilityScope);

            if (table == null)
            {
                //do nothing end of iteration                
            }
            else
            {
                //readRoot can be either filled or null
                //if null it means that write root will be used (READ_SYNCHRO) if filled - this root will be used
                foreach (var xrow in table.IterateForwardSkip(skippingQuantity, readRoot, this._valuesLazyLoadingIsOn))
                {
                    yield return new Row<TKey, TValue>(xrow, null, !(readRoot == null), ReadLifetime);
                    //yield return new Row<TKey, TValue>(xrow._root, xrow.LinkToValue, xrow.Exists, xrow.Key, !(readRoot == null));
                }
            }
        }

        /// <summary>
        /// Iterates table backward (ordered by key descending), skipping from the last key back specified quantity of records
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="skippingQuantity"></param>
        /// <param name="AsReadVisibilityScope">Metters only for transactions where this table is in modification list
        /// <para>(by SynchronizeTables or just insert, remove.. any key modification command).</para>
        /// <para>If this parameter set to true, enumerator will return key/value,</para>
        /// <para>like they were, before transaction started (and parallel reading threds can see it).</para>
        /// </param>
        /// <returns></returns>
        public IEnumerable<Row<TKey, TValue>> SelectBackwardSkip<TKey, TValue>(string tableName, ulong skippingQuantity, bool AsReadVisibilityScope = false)
        {

            ITrieRootNode readRoot = null;
            LTrie table = GetReadTableFromBuffer(tableName, out readRoot, AsReadVisibilityScope);

            if (table == null)
            {
                //do nothing end of iteration                
            }
            else
            {
                //readRoot can be either filled or null
                //if null it means that write root will be used (READ_SYNCHRO) if filled - this root will be used
                foreach (var xrow in table.IterateBackwardSkip(skippingQuantity, readRoot, this._valuesLazyLoadingIsOn))
                {
                    yield return new Row<TKey, TValue>(xrow, null, !(readRoot == null), ReadLifetime);
                    //yield return new Row<TKey, TValue>(xrow._root, xrow.LinkToValue, xrow.Exists, xrow.Key, !(readRoot == null));
                }
            }
        }


        /// <summary>
        /// Iterates table forward (ordered by key ascending), skipping from specified key specified quantity of records
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="key"></param>
        /// <param name="skippingQuantity"></param>
        /// <param name="AsReadVisibilityScope">Metters only for transactions where this table is in modification list
        /// <para>(by SynchronizeTables or just insert, remove.. any key modification command).</para>
        /// <para>If this parameter set to true, enumerator will return key/value,</para>
        /// <para>like they were, before transaction started (and parallel reading threds can see it).</para>
        /// </param>
        /// <returns></returns>
        public IEnumerable<Row<TKey, TValue>> SelectForwardSkipFrom<TKey, TValue>(string tableName, TKey key, ulong skippingQuantity, bool AsReadVisibilityScope = false)
        {

            ITrieRootNode readRoot = null;
            LTrie table = GetReadTableFromBuffer(tableName, out readRoot, AsReadVisibilityScope);

            if (table == null)
            {
                //do nothing end of iteration                
            }
            else
            {
                byte[] btKey = DataTypesConvertor.ConvertKey<TKey>(key);

                //readRoot can be either filled or null
                //if null it means that write root will be used (READ_SYNCHRO) if filled - this root will be used
                foreach (var xrow in table.IterateForwardSkipFrom(btKey, skippingQuantity, readRoot, this._valuesLazyLoadingIsOn))
                {
                    yield return new Row<TKey, TValue>(xrow, null, !(readRoot == null), ReadLifetime);
                    //yield return new Row<TKey, TValue>(xrow._root, xrow.LinkToValue, xrow.Exists, xrow.Key, !(readRoot == null));
                }
            }
        }


        /// <summary>
        /// Iterates table backward (ordered by key descending), skipping from specified key back specified quantity of records
        /// </summary>
        /// <typeparam name="TKey"></typeparam>
        /// <typeparam name="TValue"></typeparam>
        /// <param name="tableName"></param>
        /// <param name="key"></param>
        /// <param name="skippingQuantity">if start key will be included in the final result</param>
        /// <param name="AsReadVisibilityScope">Metters only for transactions where this table is in modification list
        /// <para>(by SynchronizeTables or just insert, remove.. any key modification command).</para>
        /// <para>If this parameter set to true, enumerator will return key/value,</para>
        /// <para>like they were, before transaction started (and parallel reading threds can see it).</para>
        /// </param>
        /// <returns></returns>
        public IEnumerable<Row<TKey, TValue>> SelectBackwardSkipFrom<TKey, TValue>(string tableName, TKey key, ulong skippingQuantity, bool AsReadVisibilityScope = false)
        {

            ITrieRootNode readRoot = null;
            LTrie table = GetReadTableFromBuffer(tableName, out readRoot, AsReadVisibilityScope);

            if (table == null)
            {
                //do nothing end of iteration                
            }
            else
            {
                byte[] btKey = DataTypesConvertor.ConvertKey<TKey>(key);

                //readRoot can be either filled or null
                //if null it means that write root will be used (READ_SYNCHRO) if filled - this root will be used
                foreach (var xrow in table.IterateBackwardSkipFrom(btKey, skippingQuantity, readRoot, this._valuesLazyLoadingIsOn))
                {
                    yield return new Row<TKey, TValue>(xrow, null, !(readRoot == null), ReadLifetime);
                    //yield return new Row<TKey, TValue>(xrow._root, xrow.LinkToValue, xrow.Exists, xrow.Key, !(readRoot == null));
                }
            }
        }
        #endregion

        /// <summary>
        /// Replaces a disk table with a prepared local table. A successful replacement
        /// consumes the source files and cannot be undone by transaction rollback.
        /// Reserve the participating names and finish their writes before replacement.
        /// The two sets of files, including .rol and .rhp, must be disjoint.
        /// A missing destination may be created. An internal source keeps its name and number.
        /// Until a writer reuses it or the engine reopens, reading the consumed name returns
        /// no rows without creating files. Do not retry a completed replacement after restart.
        /// Keep a backup. After interruption verify the destination before retrying.
        /// With incremental backup enabled, the archive includes the entire replacement.
        /// Archive finalization or donor cleanup can report an error after the destination has changed.
        /// Reacquire rows and nested tables after the operation.
        /// </summary>
        /// <param name="tableName">Name of the destination table.</param>
        /// <param name="newTableFullPath">An internal table name when sourceTableBelongsToEngine is true, otherwise a path outside this engine's registered table files.</param>
        /// <param name="sourceTableBelongsToEngine">True to use a temporary table of this engine.</param>
        public void RestoreTableFromTheOtherFile(string tableName, string newTableFullPath, bool sourceTableBelongsToEngine = false)
        {
            EnsureTransactionOwner();
            EnsureReadyForRestore(tableName);
            var scheme = _transactionUnit.TransactionsCoordinator.GetSchema;
            string target = scheme.GetRestoreDestinationPath(tableName);
            DBreeze.Storage.FSR.RestoreFiles files = default;
            LTrie destination;
            LTrie source = null;
            if (sourceTableBelongsToEngine)
            {
                if (String.Equals(tableName, newTableFullPath, StringComparison.Ordinal))
                    throw new ArgumentException("Source and destination table paths must differ.", nameof(newTableFullPath));

                EnsureReadyForRestore(newTableFullPath);
                // Opening a cold donor can itself apply rollback and create companions.
                string registered = scheme.GetTablePathFromTableName(newTableFullPath);
                if (!String.IsNullOrEmpty(registered))
                    files = new DBreeze.Storage.FSR.RestoreFiles(registered, target);
                source = GetRestoreParticipant(newTableFullPath, null);
                // The donor may already be open, bypassing restore-time initialization.
                ((DBreeze.Storage.StorageLayer)source.Storage).ValidateOpenRestoreSource();
                newTableFullPath = source.Storage.Table_FileName;
                destination = GetRestoreParticipant(tableName, newTableFullPath);
            }
            else
            {
                // Acquiring a writer can create the destination. Keep the donor open
                // until that step is complete, then release it for the move.
                files = new DBreeze.Storage.FSR.RestoreFiles(newTableFullPath, target);
                using var data = DBreeze.Storage.FSR.OpenExternalRestoreSource(files);
                newTableFullPath = files.Source[0];
                scheme.RequireExternalRestoreSource(newTableFullPath);
                destination = GetRestoreParticipant(tableName, newTableFullPath);
            }

            RequireIndexMaintenanceReady(tableName);
            if (source != null)
                RequireIndexMaintenanceReady(source.TableName);
            if (!(destination.Storage is DBreeze.Storage.StorageLayer disk && disk.IsLocalDisk))
                throw new NotSupportedException("Table replacement requires a local disk destination.");

            // Reuse only this call's checked pair. Rebuild it if allocation or binding changed.
            if (files == null || files.Source[0] != newTableFullPath || files.Destination[0] != disk.Table_FileName)
                files = new DBreeze.Storage.FSR.RestoreFiles(newTableFullPath, disk.Table_FileName);

            try
            {
                files.InternalSource = source != null;
                source?.Storage.Table_Dispose();
                destination.RestoreFromDisk(files);
                tsh?.ForgetTable(tableName);
                if (source != null)
                    tsh?.ForgetTable(source.TableName);
#if NET6FUNC || NET472
                _vectorTransactionHandler?.ForgetTable(tableName);
                if (source != null)
                    _vectorTransactionHandler?.ForgetTable(source.TableName);
#endif
            }
            finally
            {
                // A failed rename also closed the donor. Let the next access reopen
                // its original files instead of reusing a disposed storage object.
                if (source != null)
                    DetachRestoreSource(source.TableName, source, files.Published);
            }
            files.CheckCleanup();
        }

        private void DetachRestoreSource(string name, LTrie source, bool consumed)
        {
            // Moving a file consumes the donor. Keeping it as a commit participant
            // would make recovery reopen a file that has intentionally moved.
            _transactionUnit.DetachRestoreSource(name, source);
            transactionWriteTables.Remove(name);
            transactionReadTables.Remove(name);
            if (String.Equals(_lastReadTableName, name, StringComparison.Ordinal))
            {
                _lastReadTableName = null;
                _lastReadTable = null;
            }

            var schema = _transactionUnit.TransactionsCoordinator.GetSchema;
            string schemaKey = schema.GetUserTableNameAsString(name);
            ulong opens;
            lock (sync_openTable)
            {
                opens = _openTable[schemaKey];
                _openTable.Remove(schemaKey);
            }
            source.TransactionIsFinished(OwnerThreadId);
            schema.CloseRestoreSource(name, source, opens, consumed);
        }

        private void RequireIndexMaintenanceReady(string name)
        {
            if (bm25 != null && name != null && (bm25.ContainsKey(name) || bm25.Values.Any(d => d.Graph == name)))
                throw new InvalidOperationException("Commit or roll back BM25 edits before changing table: " + name);
#if NET6FUNC || NET472
            _vectorTransactionHandler?.EnsureUsable();
#endif
            if (tsh?.HasEditsFor(name) == true)
                throw new InvalidOperationException("Commit or roll back WABI edits before changing table: " + name);
            _transactionUnit.TransactionsCoordinator._engine.DeferredIndexer?.RequireIdle(name);
        }

        private void EnsureReadyForRestore(string name)
        {
            RequireIndexMaintenanceReady(name);
            if ((transactionWriteTables.TryGetValue(name, out LTrie table) && table.TableIsModified) ||
                _ownedSorter.HasPendingWrites(name))
                throw new InvalidOperationException("Commit or roll back pending changes before replacing table: " + name);

            // Use the active storage for a bound table. A memory table can have a numeric path.
            if (table != null)
            {
                if (table.Storage is DBreeze.Storage.StorageLayer layer && layer.IsLocalDisk)
                    return;
            }
            else
            {
                var scheme = _transactionUnit.TransactionsCoordinator.GetSchema;
                if (scheme.IsLocalDiskTable(name))
                    return;
            }

            throw new NotSupportedException("Table replacement requires local disk storage: " + name);
        }

        private LTrie GetRestoreParticipant(string name, string restoreFrom)
        {
            if (transactionWriteTables.TryGetValue(name, out LTrie table))
                return table;

            var coordinator = _transactionUnit.TransactionsCoordinator;
            table = coordinator.GetTableForWrite(name, _transactionUnit, restoreSource: restoreFrom == null, restoreFrom);
            if (table == null)
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.DB_IS_NOT_OPERABLE,
                    coordinator.GetSchema.Engine.DBisOperableReason, new Exception());

            transactionWriteTables.Add(name, table);
            if (!(table.Storage is DBreeze.Storage.StorageLayer layer && layer.IsLocalDisk))
                throw new NotSupportedException("Table replacement requires local disk storage: " + name);
            return table;
        }
    }
}
