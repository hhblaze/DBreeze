/* 
  Copyright (C) 2012 dbreeze.tiesky.com / Alex Solovyov / Ivars Sudmalis.
  It's free software for those who think that it should be free.
*/

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using DBreeze.Utils;
using DBreeze.Exceptions;
using DBreeze.Tries;
using DBreeze.Storage;

namespace DBreeze.LianaTrie
{
    public class LTrieRootNode:ITrieRootNode
    {
        public LTrie Tree = null;
        byte[] me = null;
        public byte[] LinkToZeroNode = null;
        ushort DefaultPointerLen = 0;
        ushort DefaultRootSize = 0;
        public byte[] EmptyPointer = null;
        private readonly long _committedReadEpoch;
        // The physical incarnation is shared by all rows from this immutable
        // root. Rows use their former per-row incarnation slot for an exact
        // value epoch, keeping their allocation size unchanged.
        internal readonly DateTime StorageIncarnation;
        private CommittedReadNode[] _committedReadPathNodes;

        /// <summary>
        /// Indicates quantity of Records in the table
        /// </summary>
        public ulong RecordsCount = 0;

        public LTrieRootNode(LTrie tree)
        {
            Tree = tree;
            StorageIncarnation = tree.Storage.StorageFixTime;
            DefaultPointerLen = Tree.Storage.TrieSettings.POINTER_LENGTH;
            DefaultRootSize = Tree.Storage.TrieSettings.ROOT_SIZE;

            //me = new byte[Tree.Storage.TreeSettings.ROOT_SIZE];
            LinkToZeroNode = new byte[DefaultPointerLen];

            this.EmptyPointer = new byte[DefaultPointerLen];

            _committedReadEpoch = tree.DtTableFixed;

            //Reading Root Node
            this.ReadRootNode();


        }

        // A live NestedTable can outlast a writer's commit. Replace only its cached
        // read root, leaving roots held by previously returned rows alone.
        internal static LTrieRootNode GetNestedReadRoot(LTrie tree, ref LTrieRootNode cached)
        {
            if (cached == null || !tree.IsCurrentReadVersion(cached._committedReadEpoch))
                cached = new LTrieRootNode(tree);
            return cached;
        }

        internal static LTrieRow ReadNestedDirect(LTrie tree, byte[] link, ushort pointerLength,
            bool useCache, bool lazy)
        {
            // Physical record reads do not walk the tree. The existing root
            // already carries the storage incarnation for both views.
            return tree.rn.ReadDirect(link, pointerLength, useCache, lazy);
        }

        // A direct link is an absolute offset in the owning table. Only this
        // lookup uses its point-read path; nested iterators keep their windows.
        internal IStorage DirectStorage => Tree.Storage is NestedTableStorage nested
            ? nested.MasterStorage : Tree.Storage;

        internal LTrieRow ReadDirect(byte[] link, ushort pointerLength, bool useCache, bool lazy)
        {
            // Links encode nonnegative Int64 offsets in big-endian order. The root is
            // reserved even when the caller accesses a nested table.
            ReadOnlySpan<byte> address = link.AsSpan().TrimStart((byte)0);
            if (address.IsEmpty || address.Length > sizeof(long) ||
                (address.Length == sizeof(long) && address[0] >= 0x80) ||
                (address.Length == 1 && address[0] < DefaultRootSize))
                return null;

            // Own a single copy. A retained row must survive caller reuse of link.
            byte[] pointer = new byte[Math.Max(pointerLength, address.Length)];
            address.CopyTo(pointer.AsSpan(pointer.Length - address.Length));
            var row = new LTrieRow(this);
            row.InitializeLink(pointer);
            long offset = checked((long)pointer.DynamicLength_To_UInt64_BigEndian());
            using var reader = DirectStorage.BeginRecordRead(useCache, point: true);
            Span<byte> probe = stackalloc byte[111];
            ReadOnlySpan<byte> data = probe;
            if (!reader.TryReadInto(offset, probe))
                data = reader.Read(offset, probe.Length);
            var header = new ValueRecordHeader(data);
            int keyEnd = header.Size + header.KeySize;
            if (keyEnd > data.Length)
            {
                data = reader.Read(offset, keyEnd, offset);
                if (keyEnd > data.Length)
                    throw new InvalidOperationException("Truncated direct record key.");
            }
            row.Key = data.Slice(header.Size, header.KeySize).ToArray();

            // Defer writer metadata too: the writer can change the record before Value.
            if (useCache || !lazy)
            {
                row.ValueStartPointer = checked(offset + keyEnd);
                row.ValueFullLength = (uint)header.ValueSize;
                row.ValueIsNull = header.IsNull;
                row.CommittedValueEpoch = reader.Epoch;
            }
            if (lazy)
                row.ReadKind = LTrieRow.ValueReadKind.Direct;
            else
            {
                row.Value = header.IsNull ? null : header.ValueSize == 0 ? Array.Empty<byte>() :
                    header.ValueSize <= data.Length - keyEnd ? data.Slice(keyEnd, header.ValueSize).ToArray() :
                    reader.Read(row.ValueStartPointer, header.ValueSize, offset);
                row.EnsureCompleteValue(row.Value);
                row.ValueIsReadOut = true;
            }
            return row;
        }

        private void ReadRootNode()
        {            
            me = this.Tree.Cache.RootNodeRead();

            //Initial file already contains filled with 0 ROOT_SIZE Len will not be 0
            //Memory and DbInTable must already have ROOT_SIZE filled with 0 and Len will not be 0

            //if (me.Length == 0)
            //{
            //    //newly created file based root, RootNodeRead, in case of empty read, will return byte[0] 
            //    //here we must create new root

            //    me = new byte[DefaultRootSize];
            //    byte[] oldRootData = null; //must stay null

            //    this.Tree.Cache.RootNodeWrite(ref me, true, ref oldRootData);
            //    //this.Tree.Cache.RootNodeWrite(this.EmptyPointer, ref me, true, ref oldRootData);

            //}           
            

            //OLD
            //if (me.Length == 0 || me[0] == 0)   //Support of the memory where field is reserved or DbInTable where initial bytes are filled with 0
            //{
            //    me = new byte[DefaultRootSize];
            //    byte[] oldRootData = null; //must stay null

             
            //    this.Tree.Cache.RootNodeWrite(ref me, true, ref oldRootData);
            //    //this.Tree.Cache.RootNodeWrite(this.EmptyPointer, ref me, true, ref oldRootData);
                
            //}
            ///////////////////

            DeserializeRootNode();
        }

     

        /// <summary>
        /// bytes[] to objects
        /// </summary>
        private void DeserializeRootNode()
        {
            //1+1+5+8+18 = 33 (if DefaultPointerLen = 6 then 34 )

            //First byte is identifier: 1 if from memory, if 0 from File - under discussion, probably we don't need this logical element.
            //Second byte is file protocol identifier starting from 1 up to 255    
            this.LinkToZeroNode = me.Substring(2, DefaultPointerLen);
            this.RecordsCount = me.Substring(2 + DefaultPointerLen, 8).To_UInt64_BigEndian();
            //dbreeze identifier 18 symbols

        }

        /// <summary>
        /// Root to byte[]
        /// </summary>
        private byte[] SerializeRootNode()
        {
            byte[] newRoot = null;

            //dbreeze.tiesky.com (18 bytes)
            byte[] dbreeze = new byte[] { 0x64, 0x62, 0x72, 0x65, 0x65, 0x7A, 0x65, 0x2E, 0x74, 0x69, 0x65, 0x73, 0x6B, 0x79, 0x2E, 0x63, 0x6F, 0x6D };

            newRoot = newRoot.ConcatMany(
                new byte[] { 1 },  //For supporting Memory Element. It shows that Root Is created                
                new byte[] { 1 }, //-File protocol identifier
                this.LinkToZeroNode,                         //Link to zero node
                this.RecordsCount.To_8_bytes_array_BigEndian(),
                dbreeze
                );

            newRoot = newRoot.EnlargeByteArray_LittleEndian(DefaultRootSize);

            return newRoot;
        }

        public void TransactionalRollBack()
        {
            try
            {
                this.Tree.Cache.TransactionalRollBack();

                //Important, Better to re-read all generation nodes for safety reasons, de bene esse
                this._generationMap.Clear();

                //And re-Read RootNode
                ReadRootNode();
            }
            catch (Exception ex)
            {
                //HERE DB MUST BECOMES NOT-OPERABLE !!!!!!!!!!!!!!!!!!!!!!!!!

                //PARTIALLY CASCADE  this.Tree.Cache.RollBack(); has wrap, others not                
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.TRANSACTIONAL_ROLLBACK_FAILED, this.Tree.TableName, ex);
            }
        }


        public void RollBack()
        {
           
            try
            {                
                this.Tree.Cache.RollBack();

                //Important, Better to re-read all generation nodes for safety reasons, de bene esse
                this._generationMap.Clear();

                //And re-Read RootNode
                ReadRootNode();
            }
            catch (Exception ex)
            {
                //HERE DB MUST BECOMES NOT-OPERABLE !!!!!!!!!!!!!!!!!!!!!!!!!

                //PARTIALLY CASCADE  this.Tree.Cache.RollBack(); has wrap, others not
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.ROLLBACK_FAILED, this.Tree.TableName, ex);                             
            }
            
        }

        public void TransactionalCommit()
        {
            try
            {
                ////rollbak will be done on the level of the tree
                this.Save_GM_nodes_Starting_From(0);

                byte[] oldRoot = me;

                //Gettign new root for save
                me = this.SerializeRootNode();

                //Synchronized inside
                //this.Tree.Cache.TransactionalCommit(this.EmptyPointer, ref me, ref oldRoot);
                                
                this.Tree.Cache.TransactionalCommit(ref me, ref oldRoot);
                
            }
            catch (Exception ex)
            {
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.TRANSACTIONAL_COMMIT_FAILED, this.Tree.TableName, ex);               
            }
        }

        public void Commit()
        {
            try
            {
                
                this.Save_GM_nodes_Starting_From(0);             

                byte[] oldRoot = me;

                me = this.SerializeRootNode();

                //Synchronized inside         
                //DBreeze.Diagnostic.SpeedStatistic.StartCounter("Commit");
                //this.Tree.Cache.Commit(this.EmptyPointer, ref me, ref oldRoot);
                this.Tree.Cache.Commit(ref me, ref oldRoot);
                //DBreeze.Diagnostic.SpeedStatistic.StopCounter("Commit");

            }
            catch (Exception ex)
            {
                ////rollbak will be done on the level of the tree
          
                ////////////////////////////////////////   
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.COMMIT_FAILED, this.Tree.TableName, ex);                          
            }

        }

        internal LTrieGenerationMap _generationMap = new LTrieGenerationMap();

        

        public void Save_GM_nodes_Starting_From(int index)
        {
            //if (_generationMap.Count() == 0)
            //    return;

            //Going from last record to the first (last always has in kids references to values)
            //Saving one node after another, if node has grown up and will recide totally new place
            //in the file, then parent also has to be updated then gn.ParentChange flag will be true.

            bool ChangeParent = false;
            LTrieGenerationNode prevNode = null;


            for (int generationIndex = _generationMap.Count() - 1; generationIndex >= 0; generationIndex--)
            {
                LTrieGenerationNode generationNode = _generationMap[generationIndex];

                if (ChangeParent)
                {
                    //prev Node can't be null here

                    if (prevNode.ToRemoveFromParentNode)
                    {
                        generationNode.RemoveKidPointer(prevNode.Value);
                    }
                    else
                    {
                        generationNode.SetupKidPointer(prevNode.Value, prevNode.Pointer);
                    }

                    //Important switches
                    ChangeParent = false;
                    prevNode.ToChangeParentNode = false;
                    prevNode.ToRemoveFromParentNode = false;
                }

                if (generationIndex < index)
                    break;


                //TESTS
                //Every element which must be save we try to represent as set of GN bytes starting from 0 up to this generation node
                //and record them as Key into memory dictionary with value byte[] oldKids, later reader will be able on every iteration point to request these kids from memory
                //Probably except 0 node, because for reading it will be not interesting, there LinkZeroNode is always synchronized


                //Writing on disk
                generationNode.WriteSelf();


                if (generationIndex == 0)
                {
                    //Setting new LinkToZeroNode for Writing in into the ROOT

                    this.LinkToZeroNode = generationNode.Pointer;

                    //Console.WriteLine("SAVING KEY: {0}", visualizeGenerationMap());
                }

                //Setting up vital variables
                prevNode = generationNode;
                ChangeParent = generationNode.ToChangeParentNode;


            }
        }


        /// <summary>
        /// 
        /// </summary>
        /// <param name="key"></param>
        /// <param name="value"></param>
        /// <param name="WasUpdated">true means that value existed and was updated</param>
        /// <param name="dontUpdateIfExists">When true - if value exists, we dont update it. If WasUpdated = true then we value exists, if false - we have inserted new one</param>
        /// <returns></returns>
        public byte[] AddKey(ref byte[] key, ref byte[] value, out bool WasUpdated, bool dontUpdateIfExists)
        {
            WasUpdated = false;
            ValidateKeyLength(key);
            return AddKeyValidated(ref key, ref value, out WasUpdated, dontUpdateIfExists);
        }

        // LTrie calls these guards before entering the rollback region. Direct root callers
        // use the public methods above and below, which enforce the same checks.
        internal static void ValidateKeyLength(byte[] key)
        {
            if (key != null && key.Length > UInt16.MaxValue)
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.KEY_IS_TOO_LONG);
        }

        internal static void ValidateChangeKeys(byte[] oldKey, byte[] newKey)
        {
            // A null insertion is a no-op at the root. Reject it before removing a rename source.
            if (oldKey == null || newKey == null)
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.KEY_CANT_BE_NULL);
        }

        internal static void ValidatePartialWrite(byte[] key, byte[] value)
        {
            ValidateKeyLength(key);
            if (key != null && value == null)
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.PARTIAL_VALUE_CANT_BE_NULL);
        }

        internal byte[] AddKeyValidated(ref byte[] key, ref byte[] value, out bool WasUpdated, bool dontUpdateIfExists)
        {
            WasUpdated = false;
            if (key == null)
                return null;

            LTrieGenerationNode gn = null;

            if (_generationMap.Count() == 0)
            {
                //Loading it from Link TO ZERO Pointer
                gn = new LTrieGenerationNode(this);
                gn.Pointer = this.LinkToZeroNode;
                //gn.Value=0; - default
                _generationMap.Add(0, gn);

                gn.ReadSelf(false);
            }


            LTrieGenerationNode.WriteStep res = default;

            byte[] key1 = null; //we need it as null
            byte[] val1 = null;

            //len can be expanded inside of the algorithm maximum by one
            int len = key.Length;

            bool cleanCheck = true;



            /*Special case key is empty byte[0] */
            if (key.Length == 0)
            {
                //Saving byte[0] key
                res = _generationMap[0].SetupKidWithValue((byte)0, true, ref key, ref value, false, out WasUpdated, dontUpdateIfExists);

                return res.ValueLink;
            }
            /**/


            for (int i = 0; i < len; i++)
            {
                //Getting kid from actual generation map

                if (cleanCheck && i != 0 && _generationMap.ContainsKey(i) && _generationMap[i].Value != key[i - 1])
                {
                    cleanCheck = false;

                    //In case if i>0, it's not the first element and we have to compare if there are generation mapsstarting from this point.
                    //If generationMap[i] exists and it's value not that what we want, we have to clean full in memory generation map as 

                    //Save_node... up to i
                    Save_GM_nodes_Starting_From(i);

                    //Remove Gen Map starting from... i
                    _generationMap.RemoveBiggerOrEqualThenKey(i);
                }

                if (!_generationMap.ContainsKey(i))
                {
                    //All ok, for the first generation node        

                    //We read or create generation map
                    //And add it to the _generationMap

                    gn = new LTrieGenerationNode(this);
                    gn.Value = key[i - 1];
                    gn.Pointer = _generationMap[i - 1].KidsInNode.GetPointerToTheKid(key[i - 1]);
                    //gn.Pointer = _generationMap[i - 1].GetKidPointer(key[i - 1]);

                    _generationMap.Add(i, gn);

                    if (gn.Pointer != null)
                        gn.ReadSelf(false);
                    else
                        gn.Pointer = new byte[DefaultPointerLen];       //!!!!!!!!!!!!! Check if it'S really necessary or we can leave it as null
                }


                //Generation Node in this trie can have link to kids [0-255] and link to the value.
                //If Kids>0 && Value Link is not Default Empty Pointer, then this value-link refers to the end of the sentence.
                //If Kids==0 && Value Link is not Default Empty Pointer, then this value-link refers to the sentence which can go after this last character, so also to the value.
                //Dual behaviour.


                if (res.KeyOldKid != null)
                {
                    //It means that on this stage probably we have to setup both kids
                    //We can check Length of both keys and their current condition

                    //key1 = res.KeyOldKid; //we need it as null
                    val1 = res.ValPtrOldKid;


                    if ((res.KeyOldKid.Length - 1) < i)
                    {
                        _generationMap[i].SetupKidWithValue((byte)0, true, ref key1, ref val1, true, out WasUpdated, dontUpdateIfExists);
                    }
                    else
                    {
                        _generationMap[i].SetupKidWithValue(res.KeyOldKid[i], false, ref key1, ref val1, true, out WasUpdated, dontUpdateIfExists);
                    }

                }


                //One more only then we setup value, otherwise we bind to the kid, Check Docs in fileDb LtrieSpreadExample1.jpg
                res = _generationMap[i].SetupKidWithValue(((i == key.Length) ? (byte)0 : key[i]), (i == key.Length), ref key, ref value, false, out WasUpdated, dontUpdateIfExists);

                if (!res.IterateFurther)
                {
                    //After setting up value, we can just exit
                    return res.ValueLink;
                }
                else
                {
                    //we don't need value on this phase, we can go on further

                    //Expanding iteration cycle by one and, on the next iteration cycle we should go out from the loop.
                    if (i == (key.Length - 1))
                        len++;
                }



            }

            //Should not happen as null, we have to return link to the full value
            return null;
        }


        /// <summary>
        /// Returns link to the full value together with the key
        /// </summary>
        /// <param name="key"></param>
        /// <param name="value"></param>
        /// <param name="startIndex"></param>
        /// <param name="WasUpdated">indicates that key we insert, already existed in the system and was updated</param>
        /// <returns></returns>
        public byte[] AddKeyPartially(ref byte[] key, ref byte[] value, uint startIndex, out long valueStartPtr,out bool WasUpdated)
        {
            WasUpdated = false;
            ValidatePartialWrite(key, value);
            return AddKeyPartiallyValidated(ref key, ref value, startIndex, out valueStartPtr, out WasUpdated);
        }

        internal byte[] AddKeyPartiallyValidated(ref byte[] key, ref byte[] value, uint startIndex, out long valueStartPtr, out bool WasUpdated)
        {
            WasUpdated = false;
            if (key == null)
            {
                valueStartPtr = -1;
                return null;
            }

            LTrieGenerationNode gn = null;

            if (_generationMap.Count() == 0)
            {
                //Loading it from Link TO ZERO Pointer
                gn = new LTrieGenerationNode(this);
                gn.Pointer = this.LinkToZeroNode;
                //gn.Value=0; - default
                _generationMap.Add(0, gn);

                gn.ReadSelf(false);
            }


            LTrieGenerationNode.WriteStep res = default;

            byte[] key1 = null; //we need it as null
            byte[] val1 = null;

            //len can be expanded inside of the algorithm maximum by one
            int len = key.Length;

            bool cleanCheck = true;

            /*Special case key is empty byte[0] */
            if (key.Length == 0)
            {                
                //Saving byte[0] key
                res = _generationMap[0].SetupKidWithValuePartially((byte)0, true, ref key, ref value, false, startIndex, out valueStartPtr, out WasUpdated);

                return res.ValueLink;
            }
            /**/

            for (int i = 0; i < len; i++)
            {
                //Getting kid from actual generation map

                if (cleanCheck && i != 0 && _generationMap.ContainsKey(i) && _generationMap[i].Value != key[i - 1])
                {
                    cleanCheck = false;

                    //In case if i>0, it's not the first element and we have to compare if there are generation mapsstarting from this point.
                    //If generationMap[i] exists and it's value not that what we want, we have to clean full in memory generation map as 

                    //Save_node... up to i
                    Save_GM_nodes_Starting_From(i);

                    //Remove Gen Map starting from... i
                    _generationMap.RemoveBiggerOrEqualThenKey(i);
                }

                if (!_generationMap.ContainsKey(i))
                {
                    //All ok, for the first generation node        

                    //We read or create generation map
                    //And add it to the _generationMap

                    gn = new LTrieGenerationNode(this);
                    gn.Value = key[i - 1];
                    gn.Pointer = _generationMap[i - 1].KidsInNode.GetPointerToTheKid(key[i - 1]);
                    //gn.Pointer = _generationMap[i - 1].GetKidPointer(key[i - 1]);

                    _generationMap.Add(i, gn);

                    if (gn.Pointer != null)
                        gn.ReadSelf(false);
                    else
                        gn.Pointer = new byte[DefaultPointerLen];       //!!!!!!!!!!!!! Check if it'S really necessary or we can leave it as null
                }


                //Generation Node in this trie can have link to kids [0-255] and link to the value.
                //If Kids>0 && Value Link is not Default Empty Pointer, then this value-link refers to the end of the sentence.
                //If Kids==0 && Value Link is not Default Empty Pointer, then this value-link refers to the sentence which can go after this last character, so also to the value.
                //Dual behaviour.


                if (res.KeyOldKid != null)
                {
                    //It means that on this stage probably we have to setup both kids
                    //We can check Length of both keys and their current condition

                    //key1 = res.KeyOldKid; //we need it as null
                    val1 = res.ValPtrOldKid;


                    if ((res.KeyOldKid.Length - 1) < i)
                    {
                        _generationMap[i].SetupKidWithValuePartially((byte)0, true, ref key1, ref val1, true, startIndex, out valueStartPtr, out WasUpdated);
                    }
                    else
                    {
                        _generationMap[i].SetupKidWithValuePartially(res.KeyOldKid[i], false, ref key1, ref val1, true, startIndex, out valueStartPtr, out WasUpdated);
                    }

                }


                //One more only then we setup value, otherwise we bind to the kid, Check Docs in fileDb LtrieSpreadExample1.jpg
                res = _generationMap[i].SetupKidWithValuePartially(((i == key.Length) ? (byte)0 : key[i]), (i == key.Length), ref key, ref value, false, startIndex, out valueStartPtr, out WasUpdated);

                if (!res.IterateFurther)
                {
                    //After setting up value, we can just exit
                    return res.ValueLink;
                }
                else
                {
                    //we don't need value on this phase, we can go on further

                    //Expanding iteration cycle by one and, on the next iteration cycle we should go out from the loop.
                    if (i == (key.Length - 1))
                        len++;
                }



            }

            //Should not happen as null, we have to return link to the full value
            valueStartPtr = -1;
            return null;

        }

        /// <summary>
        /// Check TransactionCommit in case of RemoveAll with file Recreation.
        /// Note if some other threads are reading parallel data, exception will be thrown in their transaction.
        /// It's correct.
        /// </summary>
        /// <param name="withFileRecreation"></param>
        public void RemoveAll(bool withFileRecreation)
        {
         

            if (!withFileRecreation)
            {
                LTrieGenerationNode gn = null;

                _generationMap.Clear();

                if (_generationMap.Count() == 0)
                {
                    //Loading it from Link TO ZERO Pointer
                    gn = new LTrieGenerationNode(this);
                    gn.Pointer = this.LinkToZeroNode;
                    //gn.Value=0; - default
                    _generationMap.Add(0, gn);

                    gn.ReadSelf(false);
                }

                
                _generationMap[0].RemoveAllKids();
            }
            else
            {               
                try
                {
                    this.Tree.Cache.RecreateDB();

                    //Important, Better to re-read all generation nodes for safety reasons, de bene esse
                    this._generationMap.Clear();

                    //And re-Read RootNode
                    ReadRootNode();
                }
                catch (Exception ex)
                {
                    ////////////////////  MADE THAT Table is not Opearable on the upper level, 
                    throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.RECREATE_TABLE_FAILED, this.Tree.TableName, ex);                    
                }
                
            }
        }

        /// <summary>
        /// Takes value fresh no committed value row.GetFullValue(false);
        /// </summary>
        /// <param name="oldKey"></param>
        /// <param name="newKey"></param>
        /// <returns></returns>
        public bool ChangeKey(ref byte[] oldKey, ref byte[] newKey)
        {
            byte[] refToInsertedValue = null;
            return this.ChangeKey(ref oldKey, ref newKey, out refToInsertedValue);
        }

        /// <summary>
        /// Takes value fresh no committed value row.GetFullValue(false);
        /// </summary>
        /// <param name="oldKey"></param>
        /// <param name="newKey"></param>
        /// <param name="refToInsertedValue">returns ptr in the file to the new key</param>
        /// <returns></returns>
        public bool ChangeKey(ref byte[] oldKey, ref byte[] newKey, out byte[] refToInsertedValue)
        {
            refToInsertedValue = null;
            ValidateChangeKeys(oldKey, newKey);
            var row = GetKey(oldKey, false, false);
            if (!row.Exists)
                return false;

            ValidateKeyLength(newKey);
            refToInsertedValue = ChangeExistingKey(row, ref oldKey, ref newKey, out _);
            return true;
        }

        internal byte[] ChangeExistingKey(LTrieRow row, ref byte[] oldKey, ref byte[] newKey, out bool updated)
        {
            byte[] oldKeyValue = row.GetFullValue(false);
            RemoveKey(ref oldKey, out _, false, out _);
            byte[] link = AddKeyValidated(ref newKey, ref oldKeyValue, out updated, false);
            return link.EnlargeByteArray_BigEndian(8);
        }
       

        /// <summary>
        /// Will return pointer to the value of the removing kid (if it existed). Otherwise NULL.
        /// </summary>
        /// <param name="key"></param>
        /// <param name="WasRemoved">indicates that value existed if true</param>
        /// <param name="retrieveDeletedValue">indicates if we should bind deleted value to the result</param>
        /// <param name="deletedValue">interesting only if WasRemoved = true and retrieveDeletedValue is true</param>
        /// <returns></returns>
        public void RemoveKey(ref byte[] key,out bool WasRemoved, bool retrieveDeletedValue, out byte[] deletedValue)
        {
            WasRemoved = false;
            deletedValue = null;
            ValidateKeyLength(key);
            RemoveKeyValidated(ref key, out WasRemoved, retrieveDeletedValue, out deletedValue);
        }

        internal void RemoveKeyValidated(ref byte[] key, out bool WasRemoved, bool retrieveDeletedValue, out byte[] deletedValue)
        {
            WasRemoved = false;
            deletedValue = null;
            if (key == null)
                return;

            LTrieGenerationNode gn = null;

            if (_generationMap.Count() == 0)
            {
                //Loading it from Link TO ZERO Pointer
                gn = new LTrieGenerationNode(this);
                gn.Pointer = this.LinkToZeroNode;
                //gn.Value=0; - default
                _generationMap.Add(0, gn);

                gn.ReadSelf(false);
            }

         

            //byte[] key1 = null; //we need it as null
            //byte[] val1 = null;

            //len can be expanded inside of the algorithm maximum by one
            int len = key.Length;

            bool cleanCheck = true;

            bool iterateFurther = false;
                     
            /*SPECIAL CASE key=byte[0]*/
            if (key.Length == 0)
            {
                _generationMap[0].RemoveKid((byte)0, true, ref key, out WasRemoved, retrieveDeletedValue, out deletedValue);

                return;
            }
            /***************************/

            for (int i = 0; i < len; i++)
            {
                //Getting kid from actual generation map

                if (cleanCheck && i != 0 && _generationMap.ContainsKey(i) && _generationMap[i].Value != key[i - 1])
                {
                    cleanCheck = false;

                    //In case if i>0, it's not the first element and we have to compare if there are generation mapsstarting from this point.
                    //If generationMap[i] exists and it's value not that what we want, we have to clean full in memory generation map as 

                    //Save_node... up to i
                    Save_GM_nodes_Starting_From(i);

                    //Remove Gen Map starting from... i
                    _generationMap.RemoveBiggerOrEqualThenKey(i);
                }

                if (!_generationMap.ContainsKey(i))
                {
                    //All ok, for the first generation node

                    //We read or create generation map
                    //And add it to the _generationMap

                    gn = new LTrieGenerationNode(this);
                    gn.Value = key[i - 1];
                    gn.Pointer = _generationMap[i - 1].KidsInNode.GetPointerToTheKid(key[i - 1]);
                    //gn.Pointer = _generationMap[i - 1].GetKidPointer(key[i - 1]);

                    _generationMap.Add(i, gn);

                    if (gn.Pointer != null)
                        gn.ReadSelf(false);
                    else
                        gn.Pointer = new byte[DefaultPointerLen];       //!!!!!!!!!!!!! Check if it'S really necessary or we can leave it as null
                }

                //Trying to remove as a result we receive information if we should iterate further
                iterateFurther = _generationMap[i].RemoveKid((i == key.Length) ? (byte)0 : key[i], (i == key.Length), ref key, out WasRemoved, retrieveDeletedValue, out deletedValue);

                if (!iterateFurther)
                {
                    break;
                }
                else
                {
                    if (i == (key.Length - 1))
                        len++;
                }
            }

        }





        //#region "Checking Of Empty Pointer"

        ///// <summary>
        ///// Checks if pointer is empty
        ///// </summary>
        ///// <param name="ptr"></param>
        ///// <returns></returns>
        //public bool _IfPointerIsEmpty(byte[] ptr)
        //{
        //    //Executes 52 ms
        //    #region "Settign up delegate"
        //    switch (this.DefaultPointerLen)
        //    {
        //        case 5:     //Gives ability to allocate file up to 1 terrabyte (1.099.511.627.775)
        //            return !(
        //                   ptr[4] != 0
        //                   ||
        //                   ptr[3] != 0
        //                   ||
        //                   ptr[2] != 0
        //                   ||
        //                   ptr[1] != 0
        //                   ||
        //                   ptr[0] != 0
        //                   );                   
        //        case 4:     //4GB
        //             return !(
        //                   ptr[3] != 0
        //                   ||
        //                   ptr[2] != 0
        //                   ||
        //                   ptr[1] != 0
        //                   ||
        //                   ptr[0] != 0
        //                   );

        //        case 3:     //17MB
        //             return !(
        //                   ptr[2] != 0
        //                   ||
        //                   ptr[1] != 0
        //                   ||
        //                   ptr[0] != 0
        //                   );

        //        case 6:     //281 Terrabytes (281.474.976.710.655)
        //             return !(
        //                    ptr[5] != 0
        //                    ||
        //                    ptr[4] != 0
        //                    ||
        //                    ptr[3] != 0
        //                    ||
        //                    ptr[2] != 0
        //                    ||
        //                    ptr[1] != 0
        //                    ||
        //                    ptr[0] != 0
        //                    );

        //        case 7:     //72 Petabytes (72.057.594.037.927.935)
        //             return !(
        //                    ptr[6] != 0
        //                    ||
        //                    ptr[5] != 0
        //                    ||
        //                    ptr[4] != 0
        //                    ||
        //                    ptr[3] != 0
        //                    ||
        //                    ptr[2] != 0
        //                    ||
        //                    ptr[1] != 0
        //                    ||
        //                    ptr[0] != 0
        //                    );                   
        //        case 2:   //65 KB
        //             return !(
        //                   ptr[1] != 0
        //                   ||
        //                   ptr[0] != 0
        //                   );                   
        //        default:
        //            return ptr._ByteArrayEquals(this.EmptyPointer);

        //    }

        //    #endregion


        //}
        //#endregion





        #region "DATA FETCHING"






        /// <summary>
        /// 
        /// </summary>
        /// <param name="key"></param>
        /// <param name="useCache"></param>
        /// <param name="ValuesLazyLoadingIsOn">if true reads key only</param>
        /// <returns></returns>
        public LTrieRow GetKey(byte[] key, bool useCache, bool ValuesLazyLoadingIsOn)
        {
            return GetKeyCore(key, useCache, ValuesLazyLoadingIsOn, preserveDirtySuffix: true);
        }

        /// <summary>
        /// Reads through a snapshot root. Snapshot generation nodes are never dirty, so changing
        /// branches only evicts the inapplicable cached suffix.
        /// </summary>
        internal LTrieRow GetKeyReadOnly(byte[] key, bool ValuesLazyLoadingIsOn)
        {
            if (Tree.CommittedReadNodeCache != null)
                return GetKeyReadOnlyFast(key, ValuesLazyLoadingIsOn, out _);
            return GetKeyCore(key, useCache: true, ValuesLazyLoadingIsOn,
                preserveDirtySuffix: false);
        }

        internal LTrieRow GetWriterPoint(byte[] key, bool lazy, LTrieRootNode writer)
        {
            if (key == null || key.Length == 0)
                return writer.GetKey(key, false, lazy);

            LTrieRow row = GetKeyReadOnlyFast(key, lazy, out int pathCount, writer);
            // Prefix rows can refer to a pointer inside a writer node. Release the same
            // suffix as GetKeyCore when the lookup actually descended into another branch.
            var map = writer._generationMap;
            int shared = Math.Min(map.Count(), pathCount);
            for (int i = 1; i < shared; i++)
            {
                if (map[i].Value == key[i - 1])
                    continue;
                map.RemoveBiggerOrEqualThenKey(i);
                break;
            }
            return row;
        }

        private LTrieRow GetKeyReadOnlyFast(byte[] key, bool valuesLazyLoadingIsOn,
            out int pathCount, LTrieRootNode writer = null)
        {
            pathCount = 0;
            var row = new LTrieRow(this) { Key = key };
            if (key == null)
                return row;

            // This root fixes the tree and epoch. At each depth the parent
            // supplies the exact child address, including after a branch change.
            var path = System.Threading.Volatile.Read(ref _committedReadPathNodes);
            if (path == null)
                path = GrowReadPath(null);
            ulong nodePointer = CommittedReadNode.ReadPointer(LinkToZeroNode, 0, DefaultPointerLen);
            CommittedReadNode node = GetCommittedReadNode(path, 0, nodePointer);
            pathCount = 1;

            if (key.Length == 0)
            {
                if (node.TryGet(256, out ulong emptyValuePointer, out _))
                    return ReadCommittedValueRow(row, key, emptyValuePointer,
                        valuesLazyLoadingIsOn);
                return row;
            }

            for (int depth = 0; depth < key.Length; depth++)
            {
                if (!node.TryGet(key[depth], out ulong pointer, out bool linkToNode))
                    return row;

                if (!linkToNode)
                    return ReadCommittedValueRow(row, key, pointer, valuesLazyLoadingIsOn);

                if (depth + 1 == path.Length)
                    path = GrowReadPath(path);
                node = GetCommittedReadNode(path, depth + 1, pointer);
                pathCount = depth + 2;
            }

            if (writer != null)
                return writer.GetKey(key, false, valuesLazyLoadingIsOn);
            if (node.TryGet(256, out ulong valuePointer, out _))
                return ReadCommittedValueRow(row, key, valuePointer,
                    valuesLazyLoadingIsOn);
            return row;
        }

        private CommittedReadNode[] GrowReadPath(CommittedReadNode[] path)
        {
            // Reserve by traversed depth. A long key can end at the first node.
            Array.Resize(ref path, path == null ? 16 : path.Length * 2);
            System.Threading.Volatile.Write(ref _committedReadPathNodes, path);
            return path;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private CommittedReadNode GetCommittedReadNode(CommittedReadNode[] path, int depth, ulong pointer)
        {
            // Publish address and immutable links together. A concurrent lookup
            // can replace a slot but cannot pair another node with this address.
            CommittedReadNode node = System.Threading.Volatile.Read(ref path[depth]);
            if (node != null && node.Pointer == pointer)
                return node;

            node = Tree.CommittedReadNodeCache.GetOrLoad(_committedReadEpoch, pointer);
            System.Threading.Volatile.Write(ref path[depth], node);
            return node;
        }

        private LTrieRow ReadCommittedValueRow(LTrieRow row, byte[] requestedKey,
            ulong valuePointer, bool valuesLazyLoadingIsOn)
        {
            long valueStartPointer;
            uint valueLength;
            byte[] storedKey;
            byte[] value = null;
            bool valueIsNull = false;
            long valueEpoch = 0;
            byte[] pointerBytes = null;

            if (valuesLazyLoadingIsOn)
            {
                if (!Tree.Cache.ReadKeyMatches(true, valuePointer, requestedKey,
                    out valueStartPointer, out valueLength, out valueIsNull, out valueEpoch))
                    return row;
            }
            else
            {
                pointerBytes = CommittedReadNode.PointerToBytes(valuePointer, DefaultPointerLen);
                Tree.Cache.ReadKeyValueCommittedPoint(pointerBytes, out valueStartPointer,
                    out valueLength, out storedKey, out value);
                if (requestedKey.Length != storedKey.Length || !requestedKey._ByteArrayEquals(storedKey))
                    return row;
            }

            if (!valuesLazyLoadingIsOn)
            {
                row.ValueStartPointer = valueStartPointer;
                row.ValueFullLength = valueLength;
                row.Value = value;
                row.ValueIsReadOut = true;
            }
            else
            {
                row.ValueStartPointer = valueStartPointer;
                row.ValueFullLength = valueLength;
                row.ValueIsNull = valueIsNull;
                row.CommittedValueEpoch = valueEpoch;
            }

            row.InitializeLink(pointerBytes ??
                CommittedReadNode.PointerToBytes(valuePointer, DefaultPointerLen));
            row.ReadKind = LTrieRow.ValueReadKind.CommittedPoint;
            return row;
        }

        private LTrieRow GetKeyCore(byte[] key, bool useCache, bool ValuesLazyLoadingIsOn,
            bool preserveDirtySuffix)
        {
            LTrieRow kv = new LTrieRow(this);

            kv.Key = key;

            //if (key == null || key.Length == 0)
            //    return kv;

            if (key == null)
                return kv;


            LTrieGenerationNode gn = null;

            if (_generationMap.Count() == 0)
            {
                //Loading it from Link TO ZERO Pointer
                gn = new LTrieGenerationNode(this);
                gn.Pointer = this.LinkToZeroNode;
                //gn.Value=0; - default
                _generationMap.Add(0, gn);

                gn.ReadSelf(useCache);
                //gn.ReadSelf();
            }

            bool cleanCheck = true;

            LTrieKid kidDef = null;
            int p = 0;

            int len = key.Length;


            /*SPECIAL CASE key = byte[0]*/
            if (key.Length == 0)
            {
                kidDef = _generationMap[0].GetKidAsValue(true, 1);
                if (kidDef.Exists)
                {
                    // GetKidValue returns the node's mutable terminal pointer.
                    kv.InitializeTerminalLink(kidDef.Ptr, !useCache && ValuesLazyLoadingIsOn);
                }
                return kv;
            }
            /****************************/

            for (int i = 0; i < len; i++)
            {
                //Getting kid from actual generation map

                if (cleanCheck && i != 0 && _generationMap.ContainsKey(i) && _generationMap[i].Value != key[i - 1])
                {
                    cleanCheck = false;

                    //The write generation map can contain dirty nodes from another branch.
                    //They must be persisted before the branch suffix is evicted; otherwise an
                    //internal read (notably ChangeKey) can silently discard preceding inserts.
                    if (preserveDirtySuffix)
                        Save_GM_nodes_Starting_From(i);

                    _generationMap.RemoveBiggerOrEqualThenKey(i);
                }

                if (!_generationMap.ContainsKey(i))
                {
                    gn = new LTrieGenerationNode(this);
                    gn.Value = key[i - 1];
                    gn.Pointer = _generationMap[i - 1].KidsInNode.GetPointerToTheKid(key[i - 1]);

                    //FIND A SOLUTION FOR THIS NULL or EMPTY POINTER
                    //if (gn.Pointer == null || this._IfPointerIsEmpty(gn.Pointer))
                    //    return kv;
                    if (gn.Pointer == null || gn.Pointer._IfPointerIsEmpty(this.DefaultPointerLen))
                        return kv;
                    
                    _generationMap.Add(i, gn);

                    gn.ReadSelf(useCache);
                    //gn.ReadSelf();
                }

                //Also if last element then supply 256 to get value not the link to value (if no value exit)
                //If kid is a link to next node we iterate further, if link on the value, we retrieve full key and value as link for TreeKVP stoping iteration
                //If link is empty (no kid) we return empty

                if (i >= key.Length)
                    p = i - 1;
                else
                    p = i;

                kidDef = _generationMap[i].GetKidAsValue((i >= (key.Length)), key[p]);

                if (kidDef.Exists)
                {
                    if (kidDef.ValueKid)
                    {
                        kv.InitializeTerminalLink(kidDef.Ptr, !useCache && ValuesLazyLoadingIsOn);
                        return kv;
                    }

                    if (!kidDef.LinkToNode)
                    {
                        //byte[] storedKey = _generationMap[i].ReadKidKeyFromValPtr(kidDef.Ptr);                                                
                        long valueStartPtr = 0;
                        uint valueLength = 0;
                        bool valueIsNull = false;
                        long valueEpoch = 0;
                        byte[] xValue = null;
                        byte[] storedKey = null;

                        if (!ValuesLazyLoadingIsOn)
                        {
                            this.Tree.Cache.ReadKeyValue(useCache, kidDef.Ptr, out valueStartPtr, out valueLength, out storedKey, out xValue);                           
                        }
                        else
                        {
                            storedKey = this.Tree.Cache.ReadKey(useCache, kidDef.Ptr,
                                out valueStartPtr, out valueLength, out valueIsNull, out valueEpoch);
                        }

                       // byte[] storedKey = this.Tree.Cache.ReadKey(useCache, kidDef.Ptr);

                        if (key.Length != storedKey.Length || !key._ByteArrayEquals(storedKey))
                            return kv;

                        if (!ValuesLazyLoadingIsOn)
                        {
                            kv.ValueStartPointer = valueStartPtr;
                            kv.ValueFullLength = valueLength;
                            kv.Value = xValue;                           
                            kv.ValueIsReadOut = true;
                        }
                        else
                        {
                            kv.ValueStartPointer = valueStartPtr;
                            kv.ValueFullLength = valueLength;
                            kv.ValueIsNull = valueIsNull;
                            kv.CommittedValueEpoch = valueEpoch;
                        }
                        kv.InitializeLink(kidDef.Ptr);
                        return kv;
                    }

                    if (i == key.Length - 1)
                        len++;

                    //iterating further
                }
                else
                    return kv;

            }



            return kv;
        }

        #endregion

        // An inclusive range with only the last two bytes varying. A common
        // prefix has one path. A compressed leaf there is the only candidate.
        // Return null to request a regular scan if key widths are mixed.
        internal IEnumerable<LTrieRow> ReadCommittedSuffixRange(byte[] low, byte[] high, bool lazy, bool reverse)
        {
            if (Tree.CommittedReadNodeCache == null) return null;
            int depth = low.Length - 2;
            if (depth < 0 || high.Length != low.Length || low[^1] != 0 || high[^1] != 255 ||
                !low.AsSpan(0, depth).SequenceEqual(high.AsSpan(0, depth))) return null;

            var path = System.Threading.Volatile.Read(ref _committedReadPathNodes) ?? GrowReadPath(null);
            ulong pointer = CommittedReadNode.ReadPointer(LinkToZeroNode, 0, DefaultPointerLen);
            var node = GetCommittedReadNode(path, 0, pointer);
            for (int i = 0; i < depth; i++)
            {
                if (!node.TryGet(low[i], out pointer, out bool branch)) return Array.Empty<LTrieRow>();
                if (!branch)
                {
                    var row = ReadRangeLeaf(pointer, low, high, lazy);
                    return row == null ? Array.Empty<LTrieRow>() : new[] { row };
                }
                if (i + 1 == path.Length) path = GrowReadPath(path);
                node = GetCommittedReadNode(path, i + 1, pointer);
            }

            // Collect addresses only, before yielding anything. A terminal
            // or deeper branch can require the general variable-width cursor.
            var links = new List<ulong>();
            for (int penultimate = low[depth]; penultimate <= high[depth]; penultimate++)
            {
                if (!node.TryGet(penultimate, out pointer, out bool branch)) continue;
                if (!branch)
                {
                    links.Add(pointer);
                    continue;
                }
                if (depth + 1 == path.Length) path = GrowReadPath(path);
                var child = GetCommittedReadNode(path, depth + 1, pointer);
                if (child.TryGet(256, out _, out _)) return null;
                for (int last = 0; last < 256; last++)
                {
                    if (!child.TryGet(last, out pointer, out branch)) continue;
                    if (branch) return null;
                    links.Add(pointer);
                }
            }
            if (reverse) links.Reverse();
            return ReadRangeLeaves(links, low, high, lazy);
        }

        private IEnumerable<LTrieRow> ReadRangeLeaves(List<ulong> links, byte[] low, byte[] high, bool lazy)
        {
            foreach (ulong link in links)
            {
                var row = ReadRangeLeaf(link, low, high, lazy);
                if (row != null) yield return row;
            }
        }

        private LTrieRow ReadRangeLeaf(ulong address, byte[] low, byte[] high, bool lazy)
        {
            byte[] link = CommittedReadNode.PointerToBytes(address, DefaultPointerLen);
            var row = new LTrieRow(this);
            if (lazy)
                row.Key = Tree.Cache.ReadIteratorKey(true, link, row);
            else
            {
                // Keep the key and eagerly requested value in the same read.
                Tree.Cache.ReadKeyValue(true, link, out var start, out var size, out var key, out var value);
                row.Key = key;
                row.ValueStartPointer = start;
                row.ValueFullLength = size;
                row.Value = value;
                row.ValueIsReadOut = true;
            }
            if (row.Key.AsSpan().SequenceCompareTo(low) < 0 || row.Key.AsSpan().SequenceCompareTo(high) > 0)
                return null;
            row.InitializeLink(link);
            return row;
        }

        // For fixed-width keys, check a prefix ending with a masked byte.
        // RootChildren has loaded the writer's root. Follow its current path
        // without materializing a row. A compressed leaf is the only possible
        // match, even if its trailing metadata differs from the requested key.
        internal bool? MatchWriterPrefix(byte[] key, int index, byte mask)
        {
            if (_generationMap.Count() == 0) return null;
            var node = _generationMap[0];
            for (int i = 0; i < index; i++)
            {
                byte label = key[i];
                if (!node.KidsInNode.IsBranch(label, out var leaf))
                {
                    if (leaf == null) return false;
                    byte[] stored = Tree.Cache.ReadKey(false, leaf, out _, out _, out _);
                    return stored.Length == key.Length &&
                        (stored[index] & mask) == (key[index] & mask) &&
                        stored.AsSpan(0, index).SequenceEqual(key.AsSpan(0, index));
                }

                int depth = i + 1;
                if (_generationMap.ContainsKey(depth))
                {
                    var child = _generationMap[depth];
                    if (child.Value == label)
                    {
                        node = child;
                        continue;
                    }
                    // As in GetKeyCore, save pending writes before switching branches.
                    Save_GM_nodes_Starting_From(depth);
                    _generationMap.RemoveBiggerOrEqualThenKey(depth);
                }
                var pointer = node.KidsInNode.GetPointerToTheKid(label);
                if (pointer == null || pointer._IfPointerIsEmpty(DefaultPointerLen)) return null;
                node = new LTrieGenerationNode(this) { Value = label, Pointer = pointer };
                node.ReadSelf(false);
                _generationMap.Add(depth, node);
            }

            // Several scales can share this branch. An empty node can survive
            // removal, so only a live row settles a hit. Otherwise request a scan.
            var kids = node.KidsInNode;
            if (kids.ContainsKid(key[index]) && GetKey(key, false, true).Exists) return true;
            for (int label = key[index] & mask; label <= (key[index] | (byte)~mask); label++)
                if (kids.ContainsKid(label)) return null;
            return false;
        }

        // After a successful point lookup on this root, a direct value link
        // on the common path can only hold the key we just read. A branch,
        // a different path or an incomplete cache requires a normal lookup.
        internal bool ShareCachedLeaf(ReadOnlySpan<byte> found, ReadOnlySpan<byte> candidate)
        {
            int length = Math.Min(Math.Min(found.Length, candidate.Length), _generationMap.Count());
            for (int i = 0; i < length; i++)
            {
                var node = _generationMap[i];
                if (found[i] != candidate[i] || (i > 0 && node.Value != found[i - 1]))
                    return false;
                if (!node.KidsInNode.IsBranch(found[i], out var pointer))
                    return pointer != null && !found.SequenceEqual(candidate);
            }
            return false;
        }

        // Use the same first node as a point lookup on this root. Readers with a
        // committed cache never consult the writer's mutable generation map.
        internal readonly struct RootChildren
        {
            private readonly CommittedReadNode committed;
            private readonly LTrieKidsInNode kids;

            internal RootChildren(LTrieRootNode root, bool useCache)
            {
                if (useCache && root.Tree.CommittedReadNodeCache != null)
                {
                    var path = System.Threading.Volatile.Read(ref root._committedReadPathNodes)
                        ?? root.GrowReadPath(null);
                    ulong pointer = CommittedReadNode.ReadPointer(root.LinkToZeroNode, 0, root.DefaultPointerLen);
                    committed = root.GetCommittedReadNode(path, 0, pointer);
                    return;
                }

                var map = root._generationMap;
                if (map.Count() == 0)
                {
                    var first = new LTrieGenerationNode(root) { Pointer = root.LinkToZeroNode };
                    first.ReadSelf(useCache);
                    map.Add(0, first);
                }
                kids = map[0].KidsInNode;
            }

            internal bool ContainsKid(byte label) => committed != null
                ? committed.TryGet(label, out _, out _)
                : kids.ContainsKid(label);
        }
    }
}
