/* 
  Copyright (C) 2012 dbreeze.tiesky.com / Alex Solovyov / Ivars Sudmalis.
  It's free software for those who think that it should be free.
*/

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using DBreeze.Storage;
using DBreeze.Exceptions;
using DBreeze.LianaTrie.Iterations;

using DBreeze.Transactions;
using DBreeze.Tries;
using DBreeze.DataTypes;
using DBreeze.Utils;

namespace DBreeze.LianaTrie
{
    /// <summary>
    /// Liana Trie. Thread safe
    /// </summary>
    public class LTrie : ITrie, ITransactable, IDisposable
    {
        internal IStorage Storage;
        internal DBreeze.Transactions.TransactionUnit BranchWriter;

        //Write Root Node, THE ONLY FOR WRITING FUNCTIONS.
        //Reading Functions create every time its own root node
        internal LTrieRootNode rn = null;
        //internal object LockRootNode = new object();

        /// <summary>
        /// Cache for overwriting nodes and values
        /// </summary>
        internal LTrieWriteCache Cache = null;
        internal CommittedReadNodeTableCache CommittedReadNodeCache = null;

        private enum WriteState : byte
        {
            Writable,
            Preparing,
            Prepared,
            Finalizing,
            Unavailable
        }

        // A table has one writer. Readers remain operable during both commit phases.
        private WriteState _writeState;
        //Locker
        //private object lock_TableIsOperatable = new object();

        //string rollBackFileName = String.Empty;

        // A data block write needs commit/rollback but does not change any
        // key. An index edit (including Flush) takes precedence until then.
        private enum Changes : byte { None, Blocks, Tree }
        private Changes _changes;
        internal bool TableIsModified
        {
            get => _changes != Changes.None;
            set => _changes = value ? Changes.Tree : Changes.None;
        }
        internal bool IndexTreeIsModified => _changes == Changes.Tree;

        internal void MarkBlockWrite()
        {
            if (_changes == Changes.None) _changes = Changes.Blocks;
        }

        bool GenerationMapSaved = true;

        /// <summary>
        /// Is by Commit and Rollback only, we will use it to return correct ReadRootNodes out to the system
        /// Access via DtTableFixed interface ITrie
        /// </summary>
        private static long _tableVersion = DateTime.UtcNow.Ticks;
        long _DtTableFixed = NextTableVersion();

        internal bool IsCurrentReadVersion(long version) => System.Threading.Volatile.Read(ref _DtTableFixed) == version;

        private static long NextTableVersion()
        {
            return System.Threading.Interlocked.Increment(ref _tableVersion);
        }

        /// <summary>
        /// Coordinator of nested tables
        /// </summary>
        internal NestedTablesCoordinator NestedTablesCoordinator = new NestedTablesCoordinator();
        internal bool NestedTable = false;

        /// <summary>
        /// Concerns Nodes, Values, DataBlocks.
        /// Flag can be setup only via nested table or transaction
        /// </summary>
        internal bool OverWriteIsAllowed = true;
        private bool _restoreOverwriteAfterTransaction;
        // Allow closed nested trees to be collected before the writer itself ends.
        private List<WeakReference<LTrie>> _nestedOverwriteRestrictions;

        internal void DisableOverwrite(LTrie owner = null)
        {
            CheckTableCanBeModified();
            if (!OverWriteIsAllowed)
                return;

            owner ??= this;
            if (owner._modificationThreadId != -1)
            {
                if (owner == this)
                    _restoreOverwriteAfterTransaction = true;
                else
                {
                    owner._nestedOverwriteRestrictions ??= new List<WeakReference<LTrie>>();
                    owner._nestedOverwriteRestrictions.Add(new WeakReference<LTrie>(this));
                }
            }
            OverWriteIsAllowed = false;
        }

        ///// <summary>
        ///// When it's on iterators, Select and SelectDirect return Row with the key and a pointer to the value.
        ///// <par>Value will be read out when we call it Row.Value.</par>
        ///// <pa>When it's off we read value together with the key in one round</pa>
        ///// </summary>
        //public bool ValuesLazyLoadingIsOn = true;


        /// <summary>
        /// Liana Trie
        /// </summary>
        /// <param name="storage"></param>
        public LTrie(IStorage storage)
        {
            Storage = storage;

            try
            {
                //Will instantiate also RollerBack
                Cache = new LTrieWriteCache(this);

                // Register a cache only after the root was read successfully.
                rn = new LTrieRootNode(this);
                CommittedReadNodeCache = CommittedReadNodeCacheRegistry.Attach(this);

                //rollBackFileName = Cache.RollBackFileName;
            }
            catch (Exception ex)
            {
                //lock (lock_TableIsOperatable)
                _writeState = WriteState.Unavailable;

                 throw new Exception(String.Format("LTrie init failed: {0}; Exception: {1}", this.TableName, ex.ToString()));
            }
           
        }

        public void Dispose() => DisposeCore(reportRemoteFailure: false);

        internal void DisposeCore(bool reportRemoteFailure)
        {
            rn?.DiscardBranches();
            BranchWriter = null;
            _writeState = WriteState.Unavailable;

            if (CommittedReadNodeCache != null)
            {
                CommittedReadNodeCache.Dispose();
                CommittedReadNodeCache = null;
            }
                       
            this.NestedTablesCoordinator.Dispose();

            if (!NestedTable)
            {
                try
                {
                    Storage.Table_Dispose();
                }
                catch when (!reportRemoteFailure || Storage is not StorageLayer { IsLocal: false })
                {
                    // Public Dispose historically performs best-effort cleanup.
                }
                finally
                {
                    try { Cache.Dispose(); }
                    catch { }
                }
            }
        }
              

        /// <summary>
        /// Will return exception, if not.
        /// Must be called by all functions
        /// </summary>
        private void CheckTableIsOperable()
        {


            if (_writeState == WriteState.Unavailable)
                throw new TableNotOperableException(this.TableName);                
            
        }

        internal void CheckTableCanBeModified()
        {
            CheckWriteState();
            // An unchanged child might not have prepared a root, but it shares the
            // prepared storage of the master table.
            if (Storage is NestedTableStorage { Owner: { } owner })
                owner._masterTrie.CheckWriteState();
        }

        private void CheckWriteState()
        {
            if (_writeState == WriteState.Writable)
                return;
            CheckTableIsOperable();
            throw new InvalidOperationException("The table is preparing or finalizing a transactional commit. Table: " + TableName);
        }

        public void Commit()
        {
            //Only available for Writing root
            this.CheckTableCanBeModified();

            this.NestedTablesCoordinator.ModificationThreadId = -1;

            if (!TableIsModified)
                return;

            try
            {

                /*Support nested tables*/
                this.NestedTablesCoordinator.Commit();
                /***********************/

                rn.Commit();

                this.NestedTablesCoordinator.CommitCycleFinished();

                //this.NestedTablesCoordinator.CloseAll();
             
                TableIsModified = false;
                GenerationMapSaved = true;
                DtTableFixed = NextTableVersion();
            }
            catch (Exception ex)
            {
                // A failed reply can follow a durable remote commit. Recovery
                // must consult the server's marker before replaying undo data.
                if (Storage is StorageLayer { CommitOutcomeUnknown: true })
                {
                    _writeState = WriteState.Unavailable;
                    throw new TableNotOperableException(
                        "Remote commit outcome unknown. Reopen the database before continuing. Table: " + TableName, ex);
                }
                this.RollBack();
                
                throw;
            }
            
            
        }

        object lock_rollback = new object();

        /// <summary>
        /// RollBack
        /// </summary>
        public void RollBack()
        {
            this.CheckTableIsOperable();
            CheckRollbackAllowed();

            this.NestedTablesCoordinator.ModificationThreadId = -1;

            if (!TableIsModified)
                return;

            try
            {
                lock (lock_rollback)
                {
                    if (!TableIsModified)
                        return;

                    // Child roots share this storage. Restore it before reading any
                    // parent value or reloading a previously overwritten nested root.
                    if (_writeState is WriteState.Preparing or WriteState.Prepared)
                    {
                        rn.TransactionalRollBack();
                        NestedTablesCoordinator.TransactionalRollback(rn);
                        _writeState = WriteState.Writable;
                    }
                    else
                    {
                        rn.RollBack();
                        NestedTablesCoordinator.Rollback(rn);
                    }

                    NestedTablesCoordinator.CommitCycleFinished();

                    TableIsModified = false;
                    GenerationMapSaved = true;
                    DtTableFixed = NextTableVersion();
                }
            }
            catch (Exception ex)
            {
                _writeState = WriteState.Unavailable;
                throw new TableNotOperableException(this.TableName,ex);                                
            }
            
        }

        // A nested root must fit entirely in the parent value. Check in wide
        // arithmetic before opening a writer or converting the byte offset.
        internal static bool TryGetNestedTableOffset(uint tableIndex, out uint offset,
            ushort rootSize = TrieSettings.DefaultRootSize)
        {
            ulong start = (ulong)tableIndex * rootSize;
            if (start + rootSize > Int32.MaxValue)
            {
                offset = 0;
                return false;
            }
            offset = (uint)start;
            return true;
        }

        internal static ArgumentOutOfRangeException InvalidNestedTableIndex(uint tableIndex) =>
            new ArgumentOutOfRangeException(nameof(tableIndex), tableIndex,
                "The entire nested table root must fit in the parent value.");

        internal static void ValidateNestedTableWriteKey(byte[] key)
        {
            if (key == null)
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.KEY_CANT_BE_NULL);
            LTrieRootNode.ValidateKeyLength(key);
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="row"></param>
        /// <param name="btKey"></param>
        /// <param name="tableIndex"></param>
        /// <param name="masterTrie"></param>
        /// <param name="insertTable">Regulates if InsertTable or SelectTable was called (ability to create table if it doesn't exist)</param>
        /// <param name="useCache">Regulates READ table thread or WRITE table thread - visibilityscope</param>
        /// <returns></returns>
        public NestedTable GetTable(LTrieRow row, ref byte[] btKey, uint tableIndex, LTrie masterTrie, bool insertTable, bool useCache)
        {
            return GetTable(row, ref btKey, tableIndex, masterTrie, insertTable, useCache, null);
        }

        internal NestedTable GetTable(LTrieRow row, ref byte[] btKey, uint tableIndex, LTrie masterTrie, bool insertTable, bool useCache, NestedTableInternal parentNestedTable)
        {
            if (insertTable)
                CheckTableCanBeModified();

            ushort rootSize = Storage.TrieSettings.ROOT_SIZE;
            if (!TryGetNestedTableOffset(tableIndex, out uint offset, rootSize))
            {
                if (insertTable)
                    throw InvalidNestedTableIndex(tableIndex);
                return new NestedTable(null, false, false);
            }

            // Direct callers also need validation outside the local rollback region.
            if (insertTable)
                ValidateNestedTableWriteKey(btKey);
            else if (btKey == null)
                return new NestedTable(null, false, false);

            // Row.GetTable uses the public overload. Preserve the same parent
            // chain as NestedTable.GetTable, including for a reader opened first.
            if (parentNestedTable == null && Storage is NestedTableStorage nested)
            {
                parentNestedTable = nested.Owner;
                parentNestedTable?.EnsureParentPresent(insertTable);
                if (insertTable)
                {
                    var current = GetKey(ref btKey, null, true);
                    if (!current.Exists || !current.CheckedRecordPointer.AsSpan().SequenceEqual(row.CheckedRecordPointer))
                        throw new InvalidOperationException("The parent row has changed. Select it again before opening a nested table.");
                    row = current;
                }
            }

            masterTrie ??= this;
            int masterWidth = masterTrie.Cache.DefaultPointerLen;
            byte[] root = null;
            // Reject mixed legacy roots before changing writer state. Reuse this
            // read for the lookup and leave any previous edits in the draft.
            if (masterWidth != NestedTableStorage.PointerLength && row.Exists)
            {
                root = row.GetPartialValue(offset, rootSize, useCache);
                if (root?.Length == rootSize)
                    NestedTableStorage.CheckRootWidth(root, masterWidth);
            }

            try
            {
                
                if (!insertTable && !row.Exists)
                {
                    //For Readers, which couldn't allocate table, we return empty DbInTable
                    return new NestedTable(null, false, false);
                }

                if (insertTable)
                {
                    //settign up modification thread
#if NET35 || NETr40
                    this.NestedTablesCoordinator.ModificationThreadId = System.Threading.Thread.CurrentThread.ManagedThreadId;

#else
                    this.NestedTablesCoordinator.ModificationThreadId = Environment.CurrentManagedThreadId;
                   
#endif


                }


                if (insertTable)
                    TableIsModified = true;

                if (masterWidth == NestedTableStorage.PointerLength && row.Exists)
                    root = row.GetPartialValue(offset, rootSize, useCache);
                long rootStart;
                byte[] fullValuePointer;
                bool expanding = root == null || root.Length < rootSize;
                if (expanding)
                {
                    if (!insertTable)
                        return new NestedTable(null, false, false);

                    byte[] emptyRoot = new byte[rootSize];
                    fullValuePointer = AddPartially(ref btKey, ref emptyRoot, offset, out long valueStart);
                    rootStart = valueStart + offset;
                    useCache = false;
                }
                else
                {
                    fullValuePointer = row.CheckedRecordPointer;
                    rootStart = row.ValueStartPointer + offset;
                }

                ulong valueAddress = fullValuePointer.DynamicLength_To_UInt64_BigEndian();
                NestedTableInternal dit;
                lock (NestedTablesCoordinator.lock_nestedTblAccess)
                {
                    // Extending an existing value can move a previously opened slot.
                    // Return the same child that the coordinator will commit.
                    dit = NestedTablesCoordinator.GetTable(btKey, valueAddress, rootStart, insertTable, offset, rootSize,
                        !insertTable && useCache, expanding && row.Exists && row.ValueFullLength < rootSize);
                    if (dit == null)
                    {
                        dit = new NestedTableInternal(true, masterTrie, rootStart, offset, useCache, parentNestedTable, ref btKey);
                        dit.BindSlot(System.Threading.Volatile.Read(ref _DtTableFixed), expanding);
                        NestedTablesCoordinator.AddNestedTable(ref btKey, valueAddress, rootStart, dit, offset, rootSize,
                            expanding && row.Exists ? row : null, !insertTable && useCache);
                    }
                    dit.quantityOpenReads++;
                }

                dit.RetainAncestorHandles();
                return new NestedTable(dit, insertTable, true);
                
            }
            catch
            {
                if (_writeState == WriteState.Writable &&
                    (Storage is not NestedTableStorage { Owner: { } owner } ||
                        owner._masterTrie._writeState == WriteState.Writable))
                    RollBack();
                //Cascade
                throw;
            }
        }


        public byte[] InsertDataBlock(ref byte[] initialPtr, ref byte[] data)
        {
            CheckTableCanBeModified();
            return this.Cache.WriteDynamicDataBlock(ref initialPtr, ref data);            
        }

        public byte[] SelectDataBlock(ref byte[] initialPtr, bool useCache)
        {
            this.CheckTableIsOperable();

            return this.Cache.ReadDynamicDataBlock(ref initialPtr, useCache);            
        }


        /// <summary>
        /// Adds key. Overload without refs
        /// </summary>
        /// <param name="key"></param>
        /// <param name="value"></param>
        /// <returns></returns>
        public byte[] Add(byte[] key, byte[] value)
        {
            bool WasUpdated = false;
            return this.Add(ref key, ref value, out WasUpdated,false);            
        }

        public byte[] Add(ref byte[] key, ref byte[] value)
        {
            bool WasUpdated = false;
            return this.Add(ref key, ref value, out WasUpdated, false);   
        }

        public byte[] Add(ref byte[] key, ref byte[] value, out bool WasUpdated)
        {
            return this.Add(ref key, ref value, out WasUpdated, false);   
        }


        /// <summary>
        /// Adds key
        /// </summary>
        /// <param name="key"></param>
        /// <param name="value"></param>
        /// <param name="WasUpdated">indicates that key we insert, already existed in the system and was updated</param>
        /// <param name="dontUpdateIfExists">When true - if value exists, we dont update it. If WasUpdated = true then we value exists, if false - we have inserted new one</param>
        /// <returns>returns physical link to value</returns>
        public byte[] Add(ref byte[] key, ref byte[] value, out bool WasUpdated, bool dontUpdateIfExists)
        {
            //indicates that key we insert, already existed in the system and was updated
            WasUpdated = false;

            this.CheckTableCanBeModified();
            if (key == null)
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.KEY_CANT_BE_NULL);
            LTrieRootNode.ValidateKeyLength(key);
            byte[] linkToVal = null;
            try
            {

                //Only available for Writing root
                linkToVal = rn.AddKeyValidated(ref key, ref value, out WasUpdated, dontUpdateIfExists);
                

                // Insert-if-absent must not remove nested data or create a false modification.
                if (!(WasUpdated && dontUpdateIfExists))
                {
                    /*********** Support of the nested tables  *******/
                    this.NestedTablesCoordinator.Remove(ref key);
                    /*************************************************/

                    TableIsModified = true;
                    GenerationMapSaved = false;
                }

                return linkToVal;
            }
            catch
            {
                this.RollBack();
                //Cascade
                throw;
            }            
        }


        /// <summary>
        /// Overload without refs
        /// </summary>
        /// <param name="key"></param>
        /// <param name="value"></param>
        /// <param name="startIndex"></param>
        /// <returns></returns>
        public byte[] AddPartially(byte[] key, byte[] value, uint startIndex, out long valueStartPtr)
        {
            bool WasUpdated = false;
            return this.AddPartially(ref key, ref value, startIndex,out valueStartPtr,out WasUpdated);
        }

        /// <summary>
        /// REMEMBER THAT 
        /// all keys are first formed in memory and then copied to the disk, so it's not for storing movies inside of the value.
        /// For storing movies (BLOBs) will be used other approach, see docu.
        /// </summary>
        /// <param name="key"></param>
        /// <param name="value"></param>
        /// <param name="startIndex"></param>
        /// <returns></returns>
        public byte[] AddPartially(ref byte[] key, ref byte[] value,uint startIndex,out long valueStartPtr)
        {
            bool WasUpdated = false;
            return this.AddPartially(ref key, ref value, startIndex, out valueStartPtr,out WasUpdated);

            //this.CheckTableIsOperable();
            //byte[] linkToVal = null;
            //try
            //{
            //    //Only available for Writing root
            //    linkToVal = rn.AddKeyPartially(ref key, ref value, startIndex, out valueStartPtr);

            //    /*********** Support of the nested tables  *******/
            //    this.NestedTablesCoordinator.MoveNestedTablesRootStart(ref key, linkToVal.DynamicLength_To_UInt64_BigEndian(), valueStartPtr);
            //    /*************************************************/

            //    TableIsModified = true;
            //    GenerationMapSaved = false;

            //    return linkToVal;
            //}
            //catch (Exception ex)
            //{
            //    this.RollBack();
            //    //Cascade
            //    throw ex;
            //}
        }

        /// <summary>
        /// REMEMBER THAT 
        /// all keys are first formed in memory and then copied to the disk, so it's not for storing movies inside of the value.
        /// For storing movies (BLOBs) will be used other approach, see docu.
        /// </summary>
        /// <param name="key"></param>
        /// <param name="value"></param>
        /// <param name="startIndex"></param>
        /// <param name="WasUpdated"></param>
        /// <returns></returns>
        public byte[] AddPartially(ref byte[] key, ref byte[] value, uint startIndex, out long valueStartPtr, out bool WasUpdated)
        {
            this.CheckTableCanBeModified();
            if (key == null)
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.KEY_CANT_BE_NULL);

            ulong resultingValueLength = (ulong)startIndex + (ulong)(value == null ? 0 : value.Length);
            if (startIndex > Int32.MaxValue || resultingValueLength > Int32.MaxValue)
                throw new ArgumentOutOfRangeException("startIndex", "The resulting value cannot exceed Int32.MaxValue bytes.");
            LTrieRootNode.ValidatePartialWrite(key, value);

            byte[] linkToVal = null;
            try
            {
                //Only available for Writing root
                linkToVal = rn.AddKeyPartiallyValidated(ref key, ref value, startIndex, out valueStartPtr, out WasUpdated);

                /*********** Support of the nested tables  *******/
                this.NestedTablesCoordinator.MoveNestedTablesRootStart(ref key, linkToVal.DynamicLength_To_UInt64_BigEndian(), valueStartPtr, WasUpdated);
                /*************************************************/

                TableIsModified = true;
                GenerationMapSaved = false;

                return linkToVal;
            }
            catch
            {
                this.RollBack();
                //Cascade
                throw;
            }
        }



        public void Remove(ref byte[] key)
        {
            bool WasRemoved = false;
            byte[] deletedValue = null;
            Remove(ref key, out WasRemoved, false, out deletedValue);

            ////Only available for Writing root
            //this.CheckTableIsOperable();

            //try
            //{                
            //    rn.RemoveKey(ref key);

            //    /*********** Support of the nested tables  *******/
            //    this.NestedTablesCoordinator.Remove(ref key);
            //    /*************************************************/

            //    TableIsModified = true;
            //    GenerationMapSaved = false;
            //}
            //catch (Exception ex)
            //{
            //    this.RollBack();

            //    throw ex;
            //}
            
        }

        /// <summary>
        /// Removes the key
        /// </summary>
        /// <param name="key"></param>
        /// <param name="WasRemoved">indicates that value existed if true</param>
        /// <param name="retrieveDeletedValue">indicates if we should bind deleted value to the result</param>
        /// <param name="deletedValue">interesting only if WasRemoved = true and retrieveDeletedValue is true</param>
        public void Remove(ref byte[] key, out bool WasRemoved, bool retrieveDeletedValue, out byte[] deletedValue)
        {
            WasRemoved = false;
            deletedValue = null;

            //Only available for Writing root
            this.CheckTableCanBeModified();
            LTrieRootNode.ValidateKeyLength(key);

            try
            {
                rn.RemoveKeyValidated(ref key, out WasRemoved, retrieveDeletedValue, out deletedValue);

                if (WasRemoved)
                {
                    /*********** Support of the nested tables  *******/
                    this.NestedTablesCoordinator.Remove(ref key);
                    /*************************************************/

                    TableIsModified = true;
                    GenerationMapSaved = false;
                }
            }
            catch
            {
                this.RollBack();

                throw;
            }

        }

        internal void RestoreFromDisk(FSR.RestoreFiles files)
        {
            CheckTableCanBeModified();
            try { ((StorageLayer)Storage).RestoreFromDisk(files); }
            catch
            {
                if (files.Published || files.ReopenFailed) _writeState = WriteState.Unavailable;
                throw;
            }

            // All pointers into the previous file, including the writer's path and nested
            // roots, are obsolete. Publish a new epoch even when both tables have equal sizes.
            try
            {
                NestedTablesCoordinator.Reset();
                DtTableFixed = NextTableVersion();
                rn = new LTrieRootNode(this);
                GenerationMapSaved = true;
            }
            catch
            {
                _writeState = WriteState.Unavailable;
                throw;
            }
        }

        public void RemoveAll(bool withFileRecreation)
        {
            //Only available for Writing root
            this.CheckTableCanBeModified();

            try
            {
                /*********** Support of the nested tables  *******/
                if (withFileRecreation)
                {
                    this.NestedTablesCoordinator.Reset();

                }
                else
                {
                    this.NestedTablesCoordinator.RemoveAll();
                }
                /*************************************************/


                rn.RemoveAll(withFileRecreation);
                if (withFileRecreation)
                {
                    // Invalidate cached read roots now. A new Select can precede Commit or RollBack.
                    DtTableFixed = NextTableVersion();
                    rn = new LTrieRootNode(this);
                }
                


                TableIsModified = true;
                GenerationMapSaved = false;
            }
            catch
            {
                if (!withFileRecreation)
                {
                    this.RollBack();
                }
                else
                {
                    _writeState = WriteState.Unavailable;
                }

                throw;
            }
            
        }

        public void ChangeKey(ref byte[] oldKey, ref byte[] newKey,out byte[] ptrToNewKey,out bool WasChanged)
        {
            ptrToNewKey = null;
            WasChanged = false;
            this.CheckTableCanBeModified();

            LTrieRootNode.ValidateChangeKeys(oldKey, newKey);
            // Missing source keys have always been a no-op, even with an oversized destination.
            LTrieRow source;
            try
            {
                source = rn.GetKey(oldKey, false, false);
            }
            catch
            {
                this.RollBack();
                throw;
            }

            if (!source.Exists)
                return;

            LTrieRootNode.ValidateKeyLength(newKey);
            try
            {
                lock (NestedTablesCoordinator.lock_nestedTblAccess)
                {
                    ptrToNewKey = rn.ChangeExistingKey(source, ref oldKey, ref newKey, out bool updated);
                    NestedTablesCoordinator.ChangeKey(oldKey, newKey, ptrToNewKey, updated, Cache);
                    WasChanged = true;
                }

                TableIsModified = true;
                GenerationMapSaved = false;
            }
            catch
            {
                this.RollBack();
                throw;
            }
        }

        public void ChangeKey(ref byte[] oldKey, ref byte[] newKey)
        {
            ChangeKey(ref oldKey, ref newKey, out _, out _);
        }
        
        
        /// <summary>
        /// Technical function.
        /// Used by Fetch SYNCHRO_READ FUNCs, which use write root node, to make last in-memory changes to flash on the disk, before commit.
        /// </summary>
        private void SaveGenerationMap()
        {
            if (!TableIsModified)
                return;

            try
            {
                if (!GenerationMapSaved)
                {
                    rn.Save_GM_nodes_Starting_From(0);
                    //To the same state brings Commit and Rollback
                    GenerationMapSaved = true;
                }


            }
            catch
            {
                this.RollBack();

                throw;
            }
        }

        
        /// <summary>
        /// Interface function which recreates every time new rootNode from itself by every new function call.
        /// and also packs root node last fixation dateTime (ROLL or COMMIT).
        /// It will be used for READ FUNC's via Transaction, they can decide if to create new instance of read root or use existing.
        /// Returns NULL is !TableIsOperable.
        /// </summary>
        /// <param name="modifiedDt"></param>
        /// <returns></returns>
        public ITrieRootNode GetTrieReadNode(out long dtTableFixed)
        {
            dtTableFixed = DtTableFixed;

            if (_writeState == WriteState.Unavailable)
                return null;

            LTrieRootNode readRootNode = new LTrieRootNode(this);
            return readRootNode;
        }



        /// <summary>
        /// if useCache = true; uses newly created root node, else uses writing root node
        /// </summary>
        /// <returns></returns>
        public ulong Count(bool useCache)
        {
            this.CheckTableIsOperable();

            if (useCache)
            {
                LTrieRootNode readRootNode = new LTrieRootNode(this);
                return readRootNode.RecordsCount;
            }
            else
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();
                return rn.RecordsCount;
            }
        }

        /// <summary>
        /// Can be used inside of DBreeze - concerns all read functions
        /// </summary>
        /// <param name="SYNCHRO_READ"></param>
        /// <returns></returns>
        public ulong Count(ITrieRootNode readRootNode)
        {
            this.CheckTableIsOperable();

            if (readRootNode==null)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                return rn.RecordsCount;

            }
            else
            {
                //LTrieRootNode readRootNode = new LTrieRootNode(this);
                return ((LTrieRootNode)readRootNode).RecordsCount;
            }
        }


        /// <summary>
        ///  if useCache = true; uses newly created root node, else uses writing root node
        /// </summary>
        /// <param name="key"></param>
        /// <param name="useCache"></param>
        /// <param name="ValuesLazyLoadingIsOn"></param>
        /// <returns></returns>
        public LTrieRow GetKey(byte[] key, bool useCache, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();


            if (useCache)
            {
                //Creating new Root -
                LTrieRootNode readRootNode = new LTrieRootNode(this);

                return readRootNode.GetKeyReadOnly(key, ValuesLazyLoadingIsOn);
            }
            else
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                return rn.GetKey(key, false, ValuesLazyLoadingIsOn);
            }

        }


        internal bool CanUseCommittedPointLookup => _writeState != WriteState.Unavailable && !TableIsModified && CommittedReadNodeCache != null &&
            Storage is StorageLayer { IsLocal: true };

        internal LTrieRow GetWriterKeyFromReadRoot(byte[] key, LTrieRootNode readRoot, bool lazy)
        {
            CheckTableIsOperable();
            return readRoot.GetWriterPoint(key, lazy, rn);
        }

        /// <summary>
        /// DBreeze compatible.
        /// Extension, which helps to READ-THREADS smartly utilize created before read-roots
        /// </summary>
        /// <param name="key"></param>
        /// <param name="readRootNode">if null then WRITE-ROOT NODE</param>
        /// <param name="ValuesLazyLoadingIsOn"></param>
        /// <returns></returns>
        public LTrieRow GetKey(ref byte[] key, ITrieRootNode readRootNode, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();


            if (readRootNode==null)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                return rn.GetKey(key, false, ValuesLazyLoadingIsOn);

            }
            else
            {
                return ((LTrieRootNode)readRootNode).GetKeyReadOnly(key, ValuesLazyLoadingIsOn);
            }
        }
 

        ////Iterate
        //public IEnumerable<LTrieRow> IterateForward(bool ValuesLazyLoadingIsOn)
        //{
        //    this.CheckTableIsOperable();

        //    LTrieRootNode readRootNode = new LTrieRootNode(this);

        //    Forward fw = new Forward(readRootNode, ValuesLazyLoadingIsOn);
        //    return fw.IterateForward(true);            
        //}

        public IEnumerable<LTrieRow> IterateForward(bool useCache, bool ValuesLazyLoadingIsOn) //bool SYNCHRO_READ
        {
            this.CheckTableIsOperable();

            if (!useCache)   //SYNCHRO_READ
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Forward fw = new Forward(rn, ValuesLazyLoadingIsOn);
                return fw.IterateForward(false);

            }
            else
            {
                LTrieRootNode readRootNode = new LTrieRootNode(this);
                Forward fw = new Forward(readRootNode, ValuesLazyLoadingIsOn);
                return fw.IterateForward(true);
            }
        }

        public IEnumerable<LTrieRow> IterateForward(ITrieRootNode readRootNode, bool ValuesLazyLoadingIsOn) //bool SYNCHRO_READ
        {
            this.CheckTableIsOperable();

            if (readRootNode == null)   //SYNCHRO_READ
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Forward fw = new Forward(rn, ValuesLazyLoadingIsOn);
                return fw.IterateForward(false);
               
            }
            else
            {
                Forward fw = new Forward((LTrieRootNode)readRootNode, ValuesLazyLoadingIsOn);
                return fw.IterateForward(true);
            }
        }

        //public IEnumerable<LTrieRow> IterateBackward(bool ValuesLazyLoadingIsOn)
        //{
        //    this.CheckTableIsOperable();

        //    LTrieRootNode readRootNode = new LTrieRootNode(this);

        //    Backward bw = new Backward(readRootNode, ValuesLazyLoadingIsOn);
        //    return bw.IterateBackward(true);
        //}

        public IEnumerable<LTrieRow> IterateBackward(bool useCache, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();

            if (!useCache)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Backward bw = new Backward(rn, ValuesLazyLoadingIsOn);
                return bw.IterateBackward(false);

            }
            else
            {
                LTrieRootNode readRootNode = new LTrieRootNode(this);

                Backward bw = new Backward(readRootNode, ValuesLazyLoadingIsOn);
                return bw.IterateBackward(true);
            }
        }

        public IEnumerable<LTrieRow> IterateBackward(ITrieRootNode readRootNode, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();

            if (readRootNode==null)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Backward bw = new Backward(rn, ValuesLazyLoadingIsOn);
                return bw.IterateBackward(false);

            }
            else
            {
                Backward bw = new Backward((LTrieRootNode)readRootNode, ValuesLazyLoadingIsOn);
                return bw.IterateBackward(true);
            }
        }
        



        ////Iterate  StartFrom
        //public IEnumerable<LTrieRow> IterateForwardStartFrom(byte[] key, bool includeStartKey, bool ValuesLazyLoadingIsOn)
        //{
        //    this.CheckTableIsOperable();

        //    LTrieRootNode readRootNode = new LTrieRootNode(this);
        //    Forward fw = new Forward(readRootNode, ValuesLazyLoadingIsOn);
        //    return fw.IterateForwardStartFrom(key, includeStartKey,true);
            
        //}

        public IEnumerable<LTrieRow> IterateForwardStartFrom(byte[] key, bool includeStartKey, bool useCache, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();

            if (!useCache)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Forward fw = new Forward(rn, ValuesLazyLoadingIsOn);
                return fw.IterateForwardStartFrom(key, includeStartKey, false);

            }
            else
            {
                LTrieRootNode readRootNode = new LTrieRootNode(this);
                Forward fw = new Forward(readRootNode, ValuesLazyLoadingIsOn);
                return fw.IterateForwardStartFrom(key, includeStartKey, true);
            }

        }

        public IEnumerable<LTrieRow> IterateForwardStartFrom(byte[] key, bool includeStartKey,ITrieRootNode readRootNode, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();

            if (readRootNode==null)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Forward fw = new Forward(rn, ValuesLazyLoadingIsOn);
                return fw.IterateForwardStartFrom(key, includeStartKey,false);

            }
            else
            {                
                Forward fw = new Forward((LTrieRootNode)readRootNode, ValuesLazyLoadingIsOn);
                return fw.IterateForwardStartFrom(key, includeStartKey,true);
            }

        }


        //public IEnumerable<LTrieRow> IterateBackwardStartFrom(byte[] key, bool includeStartKey, bool ValuesLazyLoadingIsOn)
        //{
        //    this.CheckTableIsOperable();

        //    LTrieRootNode readRootNode = new LTrieRootNode(this);
        //    Backward bw = new Backward(readRootNode, ValuesLazyLoadingIsOn);
        //    return bw.IterateBackwardStartFrom(key, includeStartKey,true);
        //}

        public IEnumerable<LTrieRow> IterateBackwardStartFrom(byte[] key, bool includeStartKey, bool useCache, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();

            if (!useCache)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Backward bw = new Backward(rn, ValuesLazyLoadingIsOn);
                return bw.IterateBackwardStartFrom(key, includeStartKey, false);

            }
            else
            {
                LTrieRootNode readRootNode = new LTrieRootNode(this);
                Backward bw = new Backward(readRootNode, ValuesLazyLoadingIsOn);
                return bw.IterateBackwardStartFrom(key, includeStartKey, true);
            }
        }

        public IEnumerable<LTrieRow> IterateBackwardStartFrom(byte[] key, bool includeStartKey, ITrieRootNode readRootNode, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();

            if (readRootNode==null)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Backward bw = new Backward(rn, ValuesLazyLoadingIsOn);
                return bw.IterateBackwardStartFrom(key, includeStartKey,false);

            }
            else
            {
                Backward bw = new Backward((LTrieRootNode)readRootNode, ValuesLazyLoadingIsOn);
                return bw.IterateBackwardStartFrom(key, includeStartKey,true);
            }
        }



        ////MIN-MAX
        //public LTrieRow IterateForwardForMinimal(bool ValuesLazyLoadingIsOn)
        //{
        //    this.CheckTableIsOperable();

        //    LTrieRootNode readRootNode = new LTrieRootNode(this);

        //    Forward bw = new Forward(readRootNode, ValuesLazyLoadingIsOn);
        //    return bw.IterateForwardForMinimal(true);
        //}

        public LTrieRow IterateForwardForMinimal(bool useCache, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();

            if (!useCache)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Forward bw = new Forward(rn, ValuesLazyLoadingIsOn);
                return bw.IterateForwardForMinimal(false);

            }
            else
            {
                LTrieRootNode readRootNode = new LTrieRootNode(this);

                Forward bw = new Forward(readRootNode, ValuesLazyLoadingIsOn);
                return bw.IterateForwardForMinimal(true);
            }
        }

        public LTrieRow IterateForwardForMinimal(ITrieRootNode readRootNode, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();

            if (readRootNode==null)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Forward bw = new Forward(rn, ValuesLazyLoadingIsOn);
                return bw.IterateForwardForMinimal(false);

            }
            else
            {
                Forward bw = new Forward((LTrieRootNode)readRootNode, ValuesLazyLoadingIsOn);
                return bw.IterateForwardForMinimal(true);
            }
        }





        public LTrieRow IterateBackwardForMaximal(bool useCache, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();

            if (!useCache)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Backward bw = new Backward(rn, ValuesLazyLoadingIsOn);
                return bw.IterateBackwardForMaximal(false);

            }
            else
            {
                LTrieRootNode readRootNode = new LTrieRootNode(this);
                Backward bw = new Backward(readRootNode, ValuesLazyLoadingIsOn);
                return bw.IterateBackwardForMaximal(true);
            }
        }

        public LTrieRow IterateBackwardForMaximal(ITrieRootNode readRootNode, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();

            if (readRootNode==null)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Backward bw = new Backward(rn, ValuesLazyLoadingIsOn);
                return bw.IterateBackwardForMaximal(false);

            }
            else
            {              
                Backward bw = new Backward((LTrieRootNode)readRootNode, ValuesLazyLoadingIsOn);
                return bw.IterateBackwardForMaximal(true);
            }
        }



        ////SKIP FROM
        //public IEnumerable<LTrieRow> IterateForwardSkipFrom(byte[] key, ulong skippingQuantity, bool ValuesLazyLoadingIsOn)
        //{
        //    this.CheckTableIsOperable();

        //    LTrieRootNode readRootNode = new LTrieRootNode(this);

        //    Forward bw = new Forward(readRootNode, ValuesLazyLoadingIsOn);
        //    return bw.IterateForwardSkipFrom(key,skippingQuantity,true);
        //}

        public IEnumerable<LTrieRow> IterateForwardSkipFrom(byte[] key, ulong skippingQuantity, bool useCache, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();

            if (!useCache)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Forward bw = new Forward(rn, ValuesLazyLoadingIsOn);
                return bw.IterateForwardSkipFrom(key, skippingQuantity, false);

            }
            else
            {
                LTrieRootNode readRootNode = new LTrieRootNode(this);
                Forward bw = new Forward(readRootNode, ValuesLazyLoadingIsOn);
                return bw.IterateForwardSkipFrom(key, skippingQuantity, true);
            }
        }

        public IEnumerable<LTrieRow> IterateForwardSkipFrom(byte[] key, ulong skippingQuantity,ITrieRootNode readRootNode, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();

            if (readRootNode==null)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Forward bw = new Forward(rn, ValuesLazyLoadingIsOn);
                return bw.IterateForwardSkipFrom(key, skippingQuantity,false);

            }
            else
            {

                Forward bw = new Forward((LTrieRootNode)readRootNode, ValuesLazyLoadingIsOn);
                return bw.IterateForwardSkipFrom(key, skippingQuantity,true);
            }
        }



        //public IEnumerable<LTrieRow> IterateBackwardSkipFrom(byte[] key, ulong skippingQuantity, bool ValuesLazyLoadingIsOn)
        //{
        //    this.CheckTableIsOperable();

        //    LTrieRootNode readRootNode = new LTrieRootNode(this);

        //    Backward bw = new Backward(readRootNode, ValuesLazyLoadingIsOn);
        //    return bw.IterateBackwardSkipFrom(key, skippingQuantity,true);
        //}

        public IEnumerable<LTrieRow> IterateBackwardSkipFrom(byte[] key, ulong skippingQuantity, bool useCache, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();

            if (!useCache)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Backward bw = new Backward(rn, ValuesLazyLoadingIsOn);
                return bw.IterateBackwardSkipFrom(key, skippingQuantity, false);

            }
            else
            {
                LTrieRootNode readRootNode = new LTrieRootNode(this);
                Backward bw = new Backward(readRootNode, ValuesLazyLoadingIsOn);
                return bw.IterateBackwardSkipFrom(key, skippingQuantity, true);
            }
        }

        public IEnumerable<LTrieRow> IterateBackwardSkipFrom(byte[] key, ulong skippingQuantity, ITrieRootNode readRootNode, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();

            if (readRootNode==null)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Backward bw = new Backward(rn, ValuesLazyLoadingIsOn);
                return bw.IterateBackwardSkipFrom(key, skippingQuantity,false);

            }
            else
            {
                Backward bw = new Backward((LTrieRootNode)readRootNode, ValuesLazyLoadingIsOn);
                return bw.IterateBackwardSkipFrom(key, skippingQuantity,true);
            }
        }



        //SKIP

        public IEnumerable<LTrieRow> IterateForwardSkip(ulong skippingQuantity, bool useCache, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();

            if (!useCache)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Forward bw = new Forward(rn, ValuesLazyLoadingIsOn);
                return bw.IterateForwardSkip(skippingQuantity, false);

            }
            else
            {
                LTrieRootNode readRootNode = new LTrieRootNode(this);
                Forward bw = new Forward(readRootNode, ValuesLazyLoadingIsOn);
                return bw.IterateForwardSkip(skippingQuantity, true);
            }
        }

        public IEnumerable<LTrieRow> IterateForwardSkip(ulong skippingQuantity, ITrieRootNode readRootNode, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();

            if (readRootNode==null)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Forward bw = new Forward(rn, ValuesLazyLoadingIsOn);
                return bw.IterateForwardSkip(skippingQuantity,false);

            }
            else
            {
                Forward bw = new Forward((LTrieRootNode)readRootNode, ValuesLazyLoadingIsOn);
                return bw.IterateForwardSkip(skippingQuantity,true);
            }
        }


        public IEnumerable<LTrieRow> IterateBackwardSkip(ulong skippingQuantity, bool useCache, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();

            if (!useCache)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Backward bw = new Backward(rn, ValuesLazyLoadingIsOn);
                return bw.IterateBackwardSkip(skippingQuantity, false);

            }
            else
            {
                LTrieRootNode readRootNode = new LTrieRootNode(this);
                Backward bw = new Backward(readRootNode, ValuesLazyLoadingIsOn);
                return bw.IterateBackwardSkip(skippingQuantity, true);
            }
        }

        public IEnumerable<LTrieRow> IterateBackwardSkip(ulong skippingQuantity, ITrieRootNode readRootNode, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();

            if (readRootNode==null)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Backward bw = new Backward(rn, ValuesLazyLoadingIsOn);
                return bw.IterateBackwardSkip(skippingQuantity,false);

            }
            else
            {
                Backward bw = new Backward((LTrieRootNode)readRootNode, ValuesLazyLoadingIsOn);
                return bw.IterateBackwardSkip(skippingQuantity,true);
            }
        }


        //Iterate From - To
        

        public IEnumerable<LTrieRow> IterateForwardFromTo(byte[] startKey, byte[] stopKey, bool includeStartKey, bool includeStopKey, bool useCache, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();

            if (!useCache)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Forward bw = new Forward(rn, ValuesLazyLoadingIsOn);
                return bw.IterateForwardFromTo(startKey, stopKey, includeStartKey, includeStopKey, false);

            }
            else
            {
                LTrieRootNode readRootNode = new LTrieRootNode(this);
                Forward bw = new Forward(readRootNode, ValuesLazyLoadingIsOn);
                return bw.IterateForwardFromTo(startKey, stopKey, includeStartKey, includeStopKey, true);
            }
        }

        public IEnumerable<LTrieRow> IterateForwardFromTo(byte[] startKey, byte[] stopKey, bool includeStartKey, bool includeStopKey, ITrieRootNode readRootNode, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();

            if (readRootNode==null)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Forward bw = new Forward(rn, ValuesLazyLoadingIsOn);
                return bw.IterateForwardFromTo(startKey, stopKey, includeStartKey, includeStopKey,false);

            }
            else
            {              
                Forward bw = new Forward((LTrieRootNode)readRootNode, ValuesLazyLoadingIsOn);
                return bw.IterateForwardFromTo(startKey, stopKey, includeStartKey, includeStopKey,true);
            }
        }

        


        public IEnumerable<LTrieRow> IterateBackwardFromTo(byte[] startKey, byte[] stopKey, bool includeStartKey, bool includeStopKey, bool useCache, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();

            if (!useCache)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Backward bw = new Backward(rn, ValuesLazyLoadingIsOn);
                return bw.IterateBackwardFromTo(startKey, stopKey, includeStartKey, includeStopKey, false);

            }
            else
            {
                LTrieRootNode readRootNode = new LTrieRootNode(this);
                Backward bw = new Backward(readRootNode, ValuesLazyLoadingIsOn);
                return bw.IterateBackwardFromTo(startKey, stopKey, includeStartKey, includeStopKey, true);
            }
        }

        public IEnumerable<LTrieRow> IterateBackwardFromTo(byte[] startKey, byte[] stopKey, bool includeStartKey, bool includeStopKey, ITrieRootNode readRootNode, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();

            if (readRootNode==null)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Backward bw = new Backward(rn, ValuesLazyLoadingIsOn);
                return bw.IterateBackwardFromTo(startKey, stopKey, includeStartKey, includeStopKey,false);

            }
            else
            {
                Backward bw = new Backward((LTrieRootNode)readRootNode, ValuesLazyLoadingIsOn);
                return bw.IterateBackwardFromTo(startKey, stopKey, includeStartKey, includeStopKey,true);
            }
        }

 
        public IEnumerable<LTrieRow> IterateForwardStartsWith(byte[] startKey, bool useCache, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();

            if (!useCache)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Forward bw = new Forward(rn, ValuesLazyLoadingIsOn);
                return bw.IterateForwardStartsWith(startKey, false);

            }
            else
            {
                LTrieRootNode readRootNode = new LTrieRootNode(this);
                Forward bw = new Forward(readRootNode, ValuesLazyLoadingIsOn);
                return bw.IterateForwardStartsWith(startKey, true);
            }
        }

        public IEnumerable<LTrieRow> IterateForwardStartsWith(byte[] startKey, ITrieRootNode readRootNode, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();

            if (readRootNode==null)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Forward bw = new Forward(rn, ValuesLazyLoadingIsOn);
                return bw.IterateForwardStartsWith(startKey,false);

            }
            else
            {
                Forward bw = new Forward((LTrieRootNode)readRootNode, ValuesLazyLoadingIsOn);
                return bw.IterateForwardStartsWith(startKey,true);
            }
        }




        //!!!!!!!!!!!!!!   add two more overloads like with starts with
#region "Iterate Forward StartsWith ClosestToPrefix"



        public IEnumerable<LTrieRow> IterateForwardStartsWithClosestToPrefix(byte[] startKey, bool useCache, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();

            if (!useCache)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Forward bw = new Forward(rn, ValuesLazyLoadingIsOn);
                return bw.IterateForwardStartsWithClosestToPrefix(startKey, false);

            }
            else
            {
                LTrieRootNode readRootNode = new LTrieRootNode(this);
                Forward bw = new Forward(readRootNode, ValuesLazyLoadingIsOn);
                return bw.IterateForwardStartsWithClosestToPrefix(startKey, true);
            }
        }


        public IEnumerable<LTrieRow> IterateForwardStartsWithClosestToPrefix(byte[] startKey, ITrieRootNode readRootNode, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();

            if (readRootNode == null)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Forward bw = new Forward(rn, ValuesLazyLoadingIsOn);
                return bw.IterateForwardStartsWithClosestToPrefix(startKey, false);

            }
            else
            {
                Forward bw = new Forward((LTrieRootNode)readRootNode, ValuesLazyLoadingIsOn);
                return bw.IterateForwardStartsWithClosestToPrefix(startKey, true);
            }
        }

#endregion



#region "Iterate Backward StartsWith ClosestToPrefix"


        public IEnumerable<LTrieRow> IterateBackwardStartsWithClosestToPrefix(byte[] startKey, bool useCache, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();

            if (!useCache)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Backward bw = new Backward(rn, ValuesLazyLoadingIsOn);
                return bw.IterateBackwardStartsWithClosestToPrefix(startKey, false);

            }
            else
            {
                LTrieRootNode readRootNode = new LTrieRootNode(this);
                Backward bw = new Backward(readRootNode, ValuesLazyLoadingIsOn);
                return bw.IterateBackwardStartsWithClosestToPrefix(startKey, true);
            }
        }

        public IEnumerable<LTrieRow> IterateBackwardStartsWithClosestToPrefix(byte[] startKey, ITrieRootNode readRootNode, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();

            if (readRootNode == null)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Backward bw = new Backward(rn, ValuesLazyLoadingIsOn);
                return bw.IterateBackwardStartsWithClosestToPrefix(startKey, false);

            }
            else
            {
                Backward bw = new Backward((LTrieRootNode)readRootNode, ValuesLazyLoadingIsOn);
                return bw.IterateBackwardStartsWithClosestToPrefix(startKey, true);

            }
        }

#endregion



        public IEnumerable<LTrieRow> IterateBackwardStartsWith(byte[] startKey, bool useCache, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();

            if (!useCache)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Backward bw = new Backward(rn, ValuesLazyLoadingIsOn);
                return bw.IterateBackwardStartsWith(startKey, false);

            }
            else
            {
                LTrieRootNode readRootNode = new LTrieRootNode(this);

                Backward bw = new Backward(readRootNode, ValuesLazyLoadingIsOn);
                return bw.IterateBackwardStartsWith(startKey, true);
            }
        }

        public IEnumerable<LTrieRow> IterateBackwardStartsWith(byte[] startKey, ITrieRootNode readRootNode, bool ValuesLazyLoadingIsOn)
        {
            this.CheckTableIsOperable();

            if (readRootNode==null)
            {
                //Flashing changes on the disk before commit. In case if the same thread uses the same root node
                this.SaveGenerationMap();

                Backward bw = new Backward(rn, ValuesLazyLoadingIsOn);
                return bw.IterateBackwardStartsWith(startKey,false);

            }
            else
            {
                Backward bw = new Backward((LTrieRootNode)readRootNode, ValuesLazyLoadingIsOn);
                return bw.IterateBackwardStartsWith(startKey,true);
            }
        }



        /// <summary>
        /// Wrapper for ITransactable
        /// </summary>
        public void SingleCommit()
        {
            this.Commit();
        }
        
        /// <summary>
        /// Wrapper for ITransactable
        /// </summary>
        public void SingleRollback()
        {
            this.RollBack();
        }
        
        public void ITRCommit()
        {
            CheckTableIsOperable();
            if (_writeState == WriteState.Prepared)
                return;

            CheckWriteState();
            NestedTablesCoordinator.ModificationThreadId = -1;
            if (!TableIsModified)
                return;

            // A failed prepare may already have saved the old reader root or
            // flushed storage. Roll it back before trying to prepare again.
            _writeState = WriteState.Preparing;
            NestedTablesCoordinator.TransactionalCommit();
            rn.TransactionalCommit();
            GenerationMapSaved = true;
            _writeState = WriteState.Prepared;
        }

        internal void ValidateCommitFinish()
        {
            CheckTableIsOperable();
            if (TableIsModified && _writeState is not (WriteState.Prepared or WriteState.Finalizing))
                throw new InvalidOperationException("Call ITRCommit successfully before ITRCommitFinished. Table: " + TableName);
        }

        public void ITRCommitFinished()
        {
            ValidateCommitFinish();
            NestedTablesCoordinator.ModificationThreadId = -1;
            if (!TableIsModified)
                return;

            // After finalization has started, some operations may already be
            // durable. An error allows a retry, but does not permit rollback.
            _writeState = WriteState.Finalizing;
            try
            {
                NestedTablesCoordinator.TransactionalCommitFinished();
                Cache.TransactionalCommitFinished();
                NestedTablesCoordinator.CommitCycleFinished();

                TableIsModified = false;
                GenerationMapSaved = true;
                DtTableFixed = NextTableVersion();
                _writeState = WriteState.Writable;
            }
            catch (Exception ex)
            {
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.TRANSACTIONAL_COMMIT_FAILED, TableName, ex);
            }
        }

        private void CheckRollbackAllowed()
        {
            if (_writeState == WriteState.Finalizing)
                throw new InvalidOperationException("Retry ITRCommitFinished after a finalization error. Table: " + TableName);
        }

        public void ITRRollBack()
        {
            CheckTableIsOperable();
            CheckRollbackAllowed();
            NestedTablesCoordinator.ModificationThreadId = -1;
            if (!TableIsModified)
                return;

            rn.TransactionalRollBack();
            NestedTablesCoordinator.TransactionalRollback(rn);
            NestedTablesCoordinator.CommitCycleFinished();

            TableIsModified = false;
            GenerationMapSaved = true;
            DtTableFixed = NextTableVersion();
            _writeState = WriteState.Writable;
        }


        public void TransactionIsFinished(int transactionThreadId)
        {
            BranchWriter = null;
            //Console.WriteLine("TransactionIsFinished ThreadId: {0}", transactionThreadId);

            AdvanceModificationSession();
            _modificationThreadId = -1;
            //////this.NestedTablesCoordinator.ModificationThreadId = -1;

            ///////*Support nested tables*/
            //////this.NestedTablesCoordinator.Rollback();
            ///////***********************/

            ////////Trying to Rollback not Commited. elements
            //////this.RollBack();

            try
            {
                RollBack();
            }
            finally
            {
                if (_restoreOverwriteAfterTransaction)
                {
                    OverWriteIsAllowed = true;
                    _restoreOverwriteAfterTransaction = false;
                }
                if (_nestedOverwriteRestrictions is { } restrictions)
                {
                    foreach (var restriction in restrictions)
                        if (restriction.TryGetTarget(out var table))
                            table.OverWriteIsAllowed = true;
                    _nestedOverwriteRestrictions = null;
                }
            }
        
        }

        public string TableName { get; set; }


        //public string RollBackFileName
        //{
        //    get
        //    {
        //        return this.rollBackFileName;
        //    }
        //}

        /// <summary>
        /// This variable becomes value more then -1 via TrasactionCoordinator, when it returns TableForWrite
        /// It becomes -1 after Transaction End call.
        /// No need of lock.
        /// </summary>
        internal int _modificationThreadId = -1;
        private const int MaxModificationSession = 0x3FFFFFFF;
        private int _modificationSessionId = 0;

        internal int ModificationSessionId
        {
            get { return System.Threading.Interlocked.CompareExchange(ref _modificationSessionId, 0, 0); }
        }

        private void AdvanceModificationSession()
        {
            int current;
            int next;
            do
            {
                current = System.Threading.Interlocked.CompareExchange(ref _modificationSessionId, 0, 0);
                next = current >= MaxModificationSession ? 1 : current + 1;
            }
            while (System.Threading.Interlocked.CompareExchange(ref _modificationSessionId, next, current) != current);
        }

        public void ModificationThreadId(int transactionThreadId)
        {
            if (_modificationThreadId != transactionThreadId)
                AdvanceModificationSession();
            _modificationThreadId = transactionThreadId;
        }


        public long DtTableFixed
        {
            get
            {
                return System.Threading.Interlocked.CompareExchange(ref _DtTableFixed, 0, 0);
            }
            set
            {
                System.Threading.Interlocked.Exchange(ref _DtTableFixed, value);
            }
        }

        // Use the same root and writer flush as a range scan. A merged scan
        // can then skip absent prefixes without opening a cursor for each.
        internal LTrieRootNode.RootChildren ReadRootChildren(ITrieRootNode readRoot)
        {
            CheckTableIsOperable();
            if (readRoot == null)
                SaveGenerationMap();

            var root = (LTrieRootNode)readRoot ?? rn;
            return new LTrieRootNode.RootChildren(root, readRoot != null);
        }
    }
}
