/* 
  Copyright (C) 2012 dbreeze.tiesky.com / Alex Solovyov / Ivars Sudmalis.
  It's free software for those who think that it should be free.
*/

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using DBreeze.Utils;
using DBreeze.SchemeInternal;

namespace DBreeze.Transactions
{   
    /// <summary>
    /// This object includes class Transaction (visible for the user) and holds internally technical transaction information.
    /// </summary>
    internal class TransactionUnit:IDisposable
    {
        // Set under _sync_transactions before removing this registration. A
        // cached table can be used without visiting the coordinator again.
        internal volatile bool Finishing;

        internal void EnsureActive()
        {
            if (Finishing)
                throw DBreeze.Exceptions.DBreezeException.Throw(
                    DBreeze.Exceptions.DBreezeException.eDBreezeExceptions.TRANSACTION_DOESNT_EXIST);
        }

        TransactionsCoordinator _transactionsCoordinator = null;
        /// <summary>
        /// Represents object which will be used by user, there we have all query methods, depending upon query we now if the table has to be locked or not.
        /// </summary>
        Transaction _transaction = null;

        //public TransactionUnit(TransactionsCoordinator transactionsCoordinator)
        //{  
        //    this._transactionsCoordinator = transactionsCoordinator;            
        //    this._transaction = new Transaction(this);           
        //}

        public TransactionUnit(int transactionType, TransactionsCoordinator transactionsCoordinator, eTransactionTablesLockTypes lockType, params string[] tables)            
        {
            this._transactionsCoordinator = transactionsCoordinator;
            this._transaction = new Transaction(transactionType, this, lockType, tables);        
        }


        /// <summary>
        /// Easy access to transactin coordinator for the Transaction which is visible for the user
        /// </summary>
        public TransactionsCoordinator TransactionsCoordinator
        {
            get { return this._transactionsCoordinator; }
        }

        /// <summary>
        /// Transaction visible for the user
        /// </summary>
        public Transaction Transaction
        {
            get { return this._transaction; }
        }
        
        /// <summary>
        /// 
        /// </summary>
        public int TransactionThreadId
        {
            get { return this._transaction.OwnerThreadId; }
        }

        
        /// <summary>
        /// Lock for all tables definitions inside current transaction
        /// </summary>
        //DbReaderWriterLock _sync_transactionWriteTables = new DbReaderWriterLock();
        DbReaderWriterLock _sync_transactionWriteTables = new DbReaderWriterLock();
        
        /// <summary>
        /// It holds all tables marked for possible mutations
        /// </summary>
        Dictionary<string, ITransactable> _transactionWriteTables;


        public void Dispose()
        {
            _transaction.ReadLifetime.Invalidate();
            
            _sync_transactionWriteTables.EnterReadLock();
            try
            {
                if (this._transactionsCoordinator.GetSchema.Engine.DBisOperable)
                {
                    if (_transactionWriteTables != null)
                    {
                        foreach (var tt in _transactionWriteTables)
                            tt.Value?.TransactionIsFinished(this._transaction.OwnerThreadId);
                    }
                }
            }
            catch (System.Exception)
            {
                throw;
            }
            finally
            {
                _sync_transactionWriteTables.ExitReadLock();
            }

            //clearing all transaction tables

            _sync_transactionWriteTables.EnterWriteLock();
            try
            {
                _transactionWriteTables?.Clear();
            }
            catch (System.Exception)
            {
                throw;
            }
            finally
            {
                _sync_transactionWriteTables.ExitWriteLock();
            }
        }

        internal int transactionWriteTablesCount = 0;
        internal int DetachedBytes;
        /// <summary>
        /// Adds a table which will take place in transaction operations.
        /// Reserved has value null, Real (which are acquired by Transaction for Write) has ITransactable filled.
        /// ITransactable = null, gives to differ from toched and reserved.
        /// </summary>
        /// <param name="tableName"></param>
        /// <param name="table">if null - will be added to Reservation table</param>
        public void AddTransactionWriteTable(string tableName, ITransactable table)
        {

            _sync_transactionWriteTables.EnterWriteLock();
            try
            {

                _transactionWriteTables ??= new Dictionary<string, ITransactable>();
                if (!_transactionWriteTables.ContainsKey(tableName))
                {
                    this._transactionWriteTables.Add(tableName, table);

                    System.Threading.Interlocked.Increment(ref transactionWriteTablesCount);
                }
                else
                {
                    if (_transactionWriteTables[tableName] == null)
                        _transactionWriteTables[tableName] = table;
                }

            }
            catch (System.Exception)
            {
                //CIRCULAR
                throw;
            }
            finally
            {
                _sync_transactionWriteTables.ExitWriteLock();
            }
        }


        // The name remains reserved until disposal. A later write can bind a fresh
        // tree through AddTransactionWriteTable, just as after SynchronizeTables.
        internal void DetachRestoreSource(string name, ITransactable source)
        {
            _sync_transactionWriteTables.EnterWriteLock();
            try
            {
                if (_transactionWriteTables.TryGetValue(name, out var table) && ReferenceEquals(table, source))
                    _transactionWriteTables[name] = null;
            }
            finally
            {
                _sync_transactionWriteTables.ExitWriteLock();
            }
        }

        // Keep the reservation order. A reserved name (including a consumed
        // restore source) can have no tree. Only real trees participate.
        internal void CaptureWriteTables(out ITransactable first, out List<ITransactable> multiple)
        {
            first = null;
            multiple = null;
            _sync_transactionWriteTables.EnterReadLock();
            try
            {
                if (_transactionWriteTables == null)
                    return;

                foreach (var entry in _transactionWriteTables)
                {
                    if (entry.Value == null)
                        continue;
                    if (first == null)
                        first = entry.Value;
                    else
                    {
                        multiple ??= new List<ITransactable> { first };
                        multiple.Add(entry.Value);
                    }
                }
            }
            finally
            {
                _sync_transactionWriteTables.ExitReadLock();
            }
        }

        public List<ITransactable> GetTransactionWriteTables()
        {
            CaptureWriteTables(out var first, out var multiple);
            if (multiple != null)
                return multiple;
            return first == null ? new List<ITransactable>() : new List<ITransactable> { first };
        }

        /// <summary>
        /// returns count of reserved tables, used by transaction just to find out if reservation (or first table modification) was done or not.
        /// reservation can be done only once.
        /// </summary>
        /// <returns></returns>
        public int TransactionWriteTablesCount
        {
            get
            {
                return System.Threading.Volatile.Read(ref transactionWriteTablesCount);
            }
        }


        /// <summary>
        /// Used inside of Transaction, we can choose fot READ or READ_SYNCHRO for READ FUNCs
        /// </summary>
        /// <param name="tableName"></param>
        /// <returns></returns>
        public bool If_TableIsReservedForWrite(string tableName)
        {
            _sync_transactionWriteTables.EnterReadLock();
            try
            {
                //MUST NOT BE USED PATTERN CHECK, look FastTest TEST_TABLE_RESERVED_FOR_WRITE and TEST_TABLE_RESERVED_FOR_WRITE_1
                //////return DbUserTables.TableNamesContains(_transactionWriteTables.Keys.ToList(), tableName);

                if (_transactionWriteTables == null)
                    return false;
                ITransactable val;
                return _transactionWriteTables.TryGetValue(tableName,out val);


                //foreach (var tin in _transactionWriteTables)
                //{
                //    if (tin.Key.Equals(tableName, StringComparison.OrdinalIgnoreCase))
                //        return true;
                //}

                //return false;

                //var kvp = _transactionWriteTables.Where(r => r.Key.Equals(tableName, StringComparison.OrdinalIgnoreCase)).FirstOrDefault();

                //returns true if tableName is found in the list and it means table is reserved.
                //In new scheme it will check RegexCompliant, together with TransactionsCoordinator.RegisterWriteTablesForTransaction
                //return !(kvp.Key == null);
            }
            catch (System.Exception)
            {
                throw;
            }
            finally
            {
                _sync_transactionWriteTables.ExitReadLock();
            }
        }


        ///// <summary>
        ///// NOT USED ANYWHERE
        ///// 
        ///// Get ITransactable by tableName.
        ///// Can return NULL, if table is not in a list of WRITE tables.
        ///// </summary>
        ///// <param name="tableName"></param>
        ///// <returns></returns>
        //public ITransactable GetTransactionWriteTable(string tableName)
        //{
        //    _sync_transactionWriteTables.EnterReadLock();
        //    try
        //    {
        //       r.KEy is tablename
        //        return _transactionWriteTables.Where(r => r.Value != null && r.Value.TableName.Equals(tableName, StringComparison.OrdinalIgnoreCase)).Select(r => r.Value).FirstOrDefault();
        //    }
        //    catch (System.Exception ex)
        //    {
        //        throw ex;
        //    }
        //    finally
        //    {
        //        _sync_transactionWriteTables.ExitReadLock();
        //    }

        //}


        // Preserve the shorter-list-first traversal of TableNamesIntersect, including
        // the argument order for equal counts. Only read the keys while holding the lock.
        internal bool IntersectsReservedTables(List<string> requested, bool reservedFirstOnTie)
        {
            _sync_transactionWriteTables.EnterReadLock();
            try
            {
                var reserved = _transactionWriteTables;
                if (reserved == null || reserved.Count == 0)
                    return false;

                if (reserved.Count < requested.Count || (reservedFirstOnTie && reserved.Count == requested.Count))
                {
                    foreach (var table in reserved)
                        foreach (string pattern in requested)
                            if (DbUserTables.PatternsIntersect(table.Key, pattern))
                                return true;
                }
                else
                {
                    foreach (string pattern in requested)
                        foreach (var table in reserved)
                            if (DbUserTables.PatternsIntersect(pattern, table.Key))
                                return true;
                }
                return false;
            }
            finally
            {
                _sync_transactionWriteTables.ExitReadLock();
            }
        }


        /// <summary>
        /// 
        /// </summary>
        public void Commit()
        {
            //calling for each table write table commit
            _sync_transactionWriteTables.EnterReadLock();
            try
            {
                if (_transactionWriteTables == null)
                    return;
                foreach (var tt in _transactionWriteTables.Where(r => r.Value != null))
                {
                    tt.Value.ITRCommit();
                }
            }
            catch (System.Exception)
            {
                //CASCADE
                throw;
            }
            finally
            {
                _sync_transactionWriteTables.ExitReadLock();
            }
        }


        /// <summary>
        /// 
        /// </summary>
        public void RollBack()
        {
            //calling for each table write table rollback
            _sync_transactionWriteTables.EnterReadLock();
            try
            {
                if (_transactionWriteTables == null)
                    return;
                foreach (var tt in _transactionWriteTables.Where(r => r.Value != null))
                {
                    tt.Value.ITRRollBack();
                }
            }
            catch (System.Exception)
            {
                //CASCADE
                throw;
            }
            finally
            {
                _sync_transactionWriteTables.ExitReadLock();
            }
        }

    }
}
