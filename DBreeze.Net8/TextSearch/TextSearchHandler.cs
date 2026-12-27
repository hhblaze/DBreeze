/* 
  Copyright (C) 2012 dbreeze.tiesky.com / Alex Solovyov / Ivars Sudmalis.
  It's a free software for those who think that it should be free.
*/

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
//using System.Threading.Tasks;

using DBreeze;
using DBreeze.Transactions;
using DBreeze.Utils;
using DBreeze.DataTypes;
using System.IO;


namespace DBreeze.TextSearch
{
    /// <summary>
    /// New instance per transaction. Is created by necessity, while inserting or selecting anything concerning TextSearch subsystem.
    /// </summary>
    internal class TextSearchHandler
    {
        private bool _hasEdits;
        private bool _indexUpdateIncomplete;

        private void EnsureIndexUpdateComplete()
        {
            if (_indexUpdateIncomplete)
                throw new InvalidOperationException("DBreeze.TextSearch: incomplete index update. Roll back the transaction before continuing.");
        }
        Transaction tran = null;
        Dictionary<string, HashSet<uint>> defferedDocIds = new Dictionary<string, HashSet<uint>>();

        /// <summary>
        /// TextSearch handler becomes universal for other entites
        /// </summary>
        public Dictionary<string, HashSet<uint>> DeferredVectors = new Dictionary<string, HashSet<uint>>();
       

        public TextSearchHandler(Transaction tran)
        {
            this.tran = tran;
        }


        /// <summary>
        /// Internal search-table structure.       
        /// </summary>
        internal class ITS
        {
            public HashSet<int> ChangedDocIds = new HashSet<int>();
            internal int QueueRows;
            internal bool AlreadyIndexed;

            /// <summary>
            /// External document index to internal - 1. Key byte, Value NestedTable
            /// </summary>
            public NestedTable e2i = null;
            /// <summary>
            /// Internal document index to external - 2. Key byte, Value NestedTable
            /// </summary>
            public NestedTable i2e = null;
            /// <summary>
            /// Searchables to insert - 3 (byte). internal docId(int)+ new byte[]{0}/new byte[]{1} (0 for current searchables, 1 for new intended to be saved searchables), Value is searchables.
            /// Insert always compares newly intended with current and if no changes exits. 
            /// Indexer replaces new with current.
            /// itbls.Value.ChangedDocIds contains IDs of changed docs per search table
            /// </summary>
            public NestedTable srch = null;

            //Key 4: LastIndexedTime tran.Select<byte, byte[]>(tbl, 4); Under index 4 we hold LastIndexedTime for that table   

            /// <summary>
            /// Key 10: [uint,byte[]] where K is BlockID[uint] (1000 words per block), Value is GzippedAndProtobufed Dictionary of [uint, byte[]] where K is ID of the word in Key2 and value its WAH reserved (init reservation 100KB per block)            
            /// </summary>
            public NestedTable blocks = null;

            /// <summary>
            /// Key 11: [int]-[0,0,0,11], Value uint; - current blockNumber
            /// </summary>
            public uint currentBlock = 0;

            /// <summary>
            /// Key 12: [int][0,0,0,12], Value uint; used number in the block
            /// </summary>
            public uint numberInBlock = 0;
            /// <summary>
            /// Key 20 : [string,byte[]] NestedTable(Index to search by words)
            /// <para>Where Key: string - word</para>
            /// <para>Value: [byte[]] BlockId[uint] + NumberInBlock[uint] (reference to Key 10)</para>
            /// </summary>
            public NestedTable words = null;

            /// <summary>
            /// Key 14 (byte): Value: int, where 0 - legacy, non-encrypted; Otherwise encryption type. 1 - ITextStreamCrypto bound to TextConfiguration.
            /// </summary>
            public int Encryption = 0;

            // Used only by in-transaction migration: newly copied nested rows are not guaranteed
            // to be visible through another read scope until commit.
            public Dictionary<string, WordInDocs> MigratedWords = null;
            public Dictionary<uint, byte[]> MigratedBlocks = null;
        }

        /// <summary>
        /// Registering all search-tables mutated during transaction
        /// </summary>
        Dictionary<string, ITS> itbls = new Dictionary<string, ITS>();

        public enum eInsertMode
        {
            Insert,
            Append,
            Remove,
            //RemoveAll
        }

        
        /// <summary>
        /// 
        /// </summary>
        /// <param name="tran"></param>
        /// <param name="tableName"></param>
        /// <param name="documentIDs"></param>
        /// <returns></returns>
        public Dictionary<byte[], HashSet<string>> GetDocumentsSearchables(Transaction tran, string tableName,  HashSet<byte[]> documentIDs)
        {
            ITS its = null;
            its = new ITS()
            {
                e2i = tran.SelectTable<byte>(tableName, 1, 0),
                srch = tran.SelectTable<byte>(tableName, 3, 0),
            };

            var encRow = tran.Select<byte, int>(tableName, 14);
            if (encRow.Exists)
                its.Encryption = encRow.Value;

            if (its.Encryption > 0 && tran._transactionUnit.TransactionsCoordinator._engine.Configuration.TextSearchConfig.TextEncryptor == null)
                throw new Exception($"Encryptor for the text search table {tableName} is null (Configuration.TextSearchConfig.TextEncryptor), set it up with your keys");

            its.e2i.ValuesLazyLoadingIsOn = false;
            its.srch.ValuesLazyLoadingIsOn = false;

            Dictionary<byte[], HashSet<string>> rdocuments = new Dictionary<byte[], HashSet<string>>();

            foreach (var documentID in documentIDs)
            {
                var r1 = its.e2i.Select<byte[], int>(documentID);

                if (r1.Exists)          //DOCUMENT EXISTS
                {                   
                    //Getting searchables for this document                
                    byte[] oldSrch = its.srch.Select<byte[], byte[]>(CreateSearchablesKey(r1.Value, 0), true).Value;
                    //rdocuments[documentID] = GetSearchablesFromByteArray_AsHashSet(oldSrch); //always instantiated hashset

                    var hs = GetSearchablesFromByteArray_AsHashSet(oldSrch,
                        its.Encryption > 0 ? tran._transactionUnit.TransactionsCoordinator._engine.Configuration.TextSearchConfig.TextEncryptor : null
                        ); //always instantiated hashset

                    rdocuments[documentID] = hs;
                    //if (Encryptor == null)
                    //    rdocuments[documentID] = hs;
                    //else
                    //{
                    //    var nhs = new HashSet<string>();                        
                    //    foreach(var el in hs)
                    //        nhs.Add(Encryptor.TextEncryptor(el,false));

                    //    rdocuments[documentID] = nhs;
                    //}
                }
            }

            return rdocuments;
        }


        /// <summary>
        /// 
        /// </summary>
        /// <param name="tran"></param>
        /// <param name="tableName"></param>
        /// <param name="documentId"></param>
        /// <param name="containsWords"></param>
        /// <param name="fullMatchWords"></param>
        /// <param name="deferredIndexing"></param>
        /// <param name="containsMinimalLength"></param>
        /// <param name="iMode"></param>        
        public void InsertDocumentText(Transaction tran, string tableName, byte[] documentId, string containsWords, string fullMatchWords, 
            bool deferredIndexing, int containsMinimalLength, eInsertMode iMode)
        {

            //tran._transactionUnit.TransactionsCoordinator._engine.Configuration.
            if (String.IsNullOrEmpty(tableName) || documentId == null)
                return;

            containsWords = containsWords ?? String.Empty;
            fullMatchWords = fullMatchWords ?? String.Empty;

            if ((iMode == eInsertMode.Append || iMode == eInsertMode.Remove) && (String.IsNullOrEmpty(containsWords) && String.IsNullOrEmpty(fullMatchWords)))
                return;           

            //tran._transactionUnit.TransactionsCoordinator._engine.Configuration.TextSearchConfig.QuantityOfWordsInBlock
            SortedSet<string> pST = this.GetWordsDefinitionFromText(containsWords, fullMatchWords, containsMinimalLength,
                tran._transactionUnit.TransactionsCoordinator._engine.Configuration.TextSearchConfig.MaximalWordSize); //flattend searchables

            StringBuilder sbPs = new StringBuilder();

            //Registering all tables for text-search in current transaction
            ITS its = null;

            if (!itbls.TryGetValue(tableName, out its))
            {
                its = new ITS()
                {
                    e2i = tran.InsertTable<byte>(tableName, 1, 0),
                    i2e = tran.InsertTable<byte>(tableName, 2, 0),
                    srch = tran.InsertTable<byte>(tableName, 3, 0),
                };


                its.e2i.ValuesLazyLoadingIsOn = false;
                its.i2e.ValuesLazyLoadingIsOn = false;
                its.srch.ValuesLazyLoadingIsOn = false;

                //Getting table encryption information
                var rowEncryption = tran.Select<byte, int>(tableName, 14);
                if (rowEncryption.Exists)
                {
                    its.Encryption = rowEncryption.Value;
                }

                if (its.Encryption == 0 && its.e2i.Count() == 0 && its.srch.Count() == 0)
                {
                    //only for empty tables
                    if (tran._transactionUnit.TransactionsCoordinator._engine.Configuration.TextSearchConfig.UseTextEncryptor)
                    {
                        //We want to use encryptor for this table
                        its.Encryption = 1; //Fixed mode 1 - ITextStreamCrypto
                    }

                    //Duplicating is ok. Early stage notification about absense of the encryptor
                    if (its.Encryption > 0 && tran._transactionUnit.TransactionsCoordinator._engine.Configuration.TextSearchConfig.TextEncryptor == null)
                        throw new Exception($"Encryptor for the text search table {tableName} is null (Configuration.TextSearchConfig.TextEncryptor), set it up with your keys");

                    //Inserting the fact, table is encrypted
                    if(its.Encryption > 0)
                        tran.Insert<byte, int>(tableName, 14, its.Encryption); //Fixed mode 1 - ITextStreamCrypto
                }

                itbls.Add(tableName, its);
            }

            //Duplicating is ok. Early stage notification about absense of the encryptor
            if (its.Encryption > 0 && tran._transactionUnit.TransactionsCoordinator._engine.Configuration.TextSearchConfig.TextEncryptor == null)
                throw new Exception($"Encryptor for the text search table {tableName} is null (Configuration.TextSearchConfig.TextEncryptor), set it up with your keys");

            //Internal document ID
            int iId = 0;

            //Searching document by externalID
            var r1 = its.e2i.Select<byte[], int>(documentId);

            if (r1.Exists)          //DOCUMENT EXISTS
            {
                iId = r1.Value;

                // Replacement supplies the whole set. Only an apparent no-op
                // needs to check whether a different set is still pending.
                if (iMode == eInsertMode.Insert)
                {
                    byte[] current = its.srch.Select<byte[], byte[]>(CreateSearchablesKey(iId, 0), true).Value;
                    var words = GetSearchablesFromByteArray_AsHashSet(current,
                        its.Encryption > 0 ? tran._transactionUnit.TransactionsCoordinator._engine.Configuration.TextSearchConfig.TextEncryptor : null);
                    if (words.SetEquals(pST) && !ReadPending(tableName, its, iId).Exists)
                        return;

                    foreach (string word in pST)
                        sbPs.Append(word).Append(' ');
                }
                else
                {
                    // Append and remove must compose with edits in this batch
                    // and with an earlier writer's deferred replacement.
                    var pending = ReadPending(tableName, its, iId);
                    byte[] basis = pending.Exists ? pending.Value :
                        its.srch.Select<byte[], byte[]>(CreateSearchablesKey(iId, 0), true).Value;
                    var words = GetSearchablesFromByteArray_AsHashSet(basis,
                        its.Encryption > 0 ? tran._transactionUnit.TransactionsCoordinator._engine.Configuration.TextSearchConfig.TextEncryptor : null);

                    bool changed = false;
                    foreach (string word in pST)
                        changed |= iMode == eInsertMode.Append ? words.Add(word) : words.Remove(word);
                    if (!changed)
                    {
                        if (pending.Exists) Schedule(tableName, its, iId, deferredIndexing);
                        return;
                    }

                    foreach (string word in words)
                        sbPs.Append(word).Append(' ');
                }
            }
            else
            {
                //DOCUMENT NEW
                if (pST.Count < 1)
                    return; //Going out, nothing to insert

                //Document is new
                if (iMode == eInsertMode.Append)
                    iMode = eInsertMode.Insert;
                else if (iMode == eInsertMode.Remove)
                    return; //Going out

                iId = checked(its.i2e.MaxDocumentId() + 1);

                its.e2i.Insert<byte[], int>(documentId, iId);
                its.i2e.Insert<int, byte[]>(iId, documentId);

                foreach (string word in pST)
                {
                    sbPs.Append(word);
                    sbPs.Append(' ');
                }
            }

            its.srch.Insert<byte[], byte[]>(CreateSearchablesKey(iId, 1),
                GetByteArrayFromSearchbles(sbPs.ToString(),
                    its.Encryption > 0 ? tran._transactionUnit.TransactionsCoordinator._engine.Configuration.TextSearchConfig.TextEncryptor : null));
            Schedule(tableName, its, iId, deferredIndexing);
        }

        private Row<byte[], byte[]> ReadPending(string tableName, ITS its, int id)
        {
            // Only this batch can have changed its pending row since commit.
            // Look up other IDs through the cached read root, so a miss does
            // not force the writer to flush and rebuild its generation map.
            bool local = its.ChangedDocIds.Contains(id) ||
                (defferedDocIds.Count != 0 && defferedDocIds.TryGetValue(tableName, out var ids) &&
                    ids.Contains((uint)id));
            return its.srch.Select<byte[], byte[]>(CreateSearchablesKey(id, 1), !local);
        }

        // A document has one pending row. The final edit determines which
        // path consumes that row, without cancelling work for other IDs.
        private void Schedule(string tableName, ITS its, int id, bool deferred)
        {
            _hasEdits = true;
            if (deferred)
            {
                its.ChangedDocIds.Remove(id);
                if (!defferedDocIds.TryGetValue(tableName, out var ids))
                    defferedDocIds.Add(tableName, ids = new HashSet<uint>());
                ids.Add((uint)id);
            }
            else
            {
                if (defferedDocIds.Count != 0 && defferedDocIds.TryGetValue(tableName, out var ids) &&
                    ids.Remove((uint)id) && ids.Count == 0)
                    defferedDocIds.Remove(tableName);
                its.ChangedDocIds.Add(id);
            }
        }

        internal class WordInDocs
        {
            /// <summary>
            /// Wah2 block id
            /// </summary>
            public uint BlockId { get; set; } = 0;
            /// <summary>
            /// Number in Wah2 block
            /// </summary>
            public uint NumberInBlock { get; set; } = 0;
            /// <summary>
            /// Processed
            /// </summary>
            public bool Processed { get; set; } = false;
            internal bool IsNew;
            /// <summary>
            /// Unzipped WABI
            /// </summary>
            public byte[] wahArray { get; set; } = null;          
        }        

        internal static WordInDocs ReadWordReference(byte[] value) =>
            WordAt(ReadPosition(value));

        private static WordInDocs WordAt(ulong position) =>
            new WordInDocs { BlockId = (uint)(position >> 32), NumberInBlock = (uint)position };

        private static ulong ReadPosition(byte[] value)
        {
            // Historical readers use the first eight bytes and preserve any suffix.
            if (value == null || value.Length < 8)
                throw new InvalidDataException("DBreeze.TextSearch: incomplete word-to-block reference");

            ulong position = BinaryPrimitives.ReadUInt64BigEndian(value);
            if ((position >> 32) == 0 || (uint)position == 0)
                throw new InvalidDataException("DBreeze.TextSearch: word references are one-based");
            return position;
        }

        internal static WABI ReadBitmap(Dictionary<uint, byte[]> block, WordInDocs word)
        {
            bool exists = block.TryGetValue(word.NumberInBlock, out byte[] value);
            // A new word needs a free slot, an existing reference needs a stored slot.
            if (exists == word.IsNew)
                throw new InvalidDataException($"DBreeze.TextSearch: inconsistent bitmap slot {word.BlockId}/{word.NumberInBlock}");
            return new WABI(value);
        }

        internal void BeforeCommit()
        {
            ClearQueryBlock();
            // An interrupted update may have consumed pending rows before
            // saving the corresponding bitmaps. Rollback discards this handler.
            EnsureIndexUpdateComplete();
            // After a successful update, a retry of the storage commit is safe.
            if (_hasEdits)
            {
                _indexUpdateIncomplete = true;
                DoIndexing(tran, itbls);
                _indexUpdateIncomplete = false;
                _hasEdits = false;
            }

            // Even a no-op edit can have acquired nested table handles.
            // Deferred IDs stay separate until the coordinator succeeds.
            itbls.Clear();
        }

        // Even a no-op text edit can leave writable nested slots cached.
        internal void ForgetTable(string name)
        {
            ClearQueryBlock();
            itbls.Remove(name);
        }

        internal bool HasEditsFor(string name) =>
            defferedDocIds.ContainsKey(name) ||
            (itbls.TryGetValue(name, out var table) && table.ChangedDocIds.Count != 0);

        internal Dictionary<string, HashSet<uint>> PendingText =>
            defferedDocIds.Count == 0 ? null : defferedDocIds;

        internal void AfterCommit()
        {
            bool startIndexer = false;
            //Trying start deffered indexer in parallel thread for text search.
            if (defferedDocIds.Count > 0)
            {
                // The queue row was committed together with the affected tables.
                defferedDocIds.Clear();
                startIndexer = true;
            }

            if(DeferredVectors.Count > 0)
            {
                tran._transactionUnit.TransactionsCoordinator._engine.DeferredIndexer.AddVectors(DeferredVectors);
                DeferredVectors.Clear();
                startIndexer = true;
            }

            if(startIndexer)
                tran._transactionUnit.TransactionsCoordinator._engine.DeferredIndexer.StartDefferedIndexing();
        }

        /// <summary>
        /// itbls and transaction must be supplied, to make it working from outside
        /// </summary>
        sealed class WordChange
        {
            public readonly HashSet<int> RemoveFrom = new HashSet<int>();
            public readonly HashSet<int> AddTo = new HashSet<int>();
            public WordInDocs Definition;
        }

        const int NewWordReferenceFlushThreshold = 100000;

        static void FlushNewWordReferences(NestedTable words, SortedDictionary<string, byte[]> pendingWords,
            ITextStreamCrypto encryptor)
        {
            // LTrie reuses the previous key path. Ordinal plaintext order keeps equal prefixes
            // adjacent; deterministic stream encryption preserves those prefixes in stored keys.
            foreach (var pendingWord in pendingWords)
            {
                if (encryptor != null)
                    words.Insert<byte[], byte[]>(encryptor.TextEncrypt(pendingWord.Key), pendingWord.Value);
                else
                    words.Insert<string, byte[]>(pendingWord.Key, pendingWord.Value);
            }

            pendingWords.Clear();
        }

        internal void DoIndexing(Transaction itran, Dictionary<string, ITS> xitbls)
        {
            byte[] btUdtStart = DateTime.UtcNow.Ticks.To_8_bytes_array_BigEndian();
            foreach (var tbl in xitbls)
            {
                ITS its = tbl.Value;
                if (its.srch == null)   //Can be instantiated in insert procedure, depending how we use indexer
                {
                    if (its.AlreadyIndexed)
                        continue;
                    its.srch = itran.InsertTable<byte>(tbl.Key, 3, 0);
                    its.srch.ValuesLazyLoadingIsOn = false;
                }
                if (its.blocks == null)
                    its.blocks = itran.InsertTable<byte>(tbl.Key, 10, 0);
                if (its.words == null)
                    its.words = itran.InsertTable<byte>(tbl.Key, 20, 0);
                if (its.currentBlock == 0)
                {
                    its.currentBlock = itran.Select<int, uint>(tbl.Key, 11).Value;
                    its.numberInBlock = itran.Select<int, uint>(tbl.Key, 12).Value;
                }

                //wheather table is encrypted
                itran.ValuesLazyLoadingIsOn = false;
                var encRow = itran.Select<byte, int>(tbl.Key, 14);
                if(encRow.Exists)
                {
                    its.Encryption = encRow.Value;
                    if (its.Encryption > 0 && itran._transactionUnit.TransactionsCoordinator._engine.Configuration.TextSearchConfig.TextEncryptor == null)
                        throw new Exception($"Encryptor for the text search table {tbl.Key} is null (Configuration.TextSearchConfig.TextEncryptor), set it up with your keys");
                }

                its.blocks.ValuesLazyLoadingIsOn = false;
                its.words.ValuesLazyLoadingIsOn = false;

                if (its.currentBlock == 0)
                {
                    its.numberInBlock = 0;
                    its.currentBlock = 1;
                }

                // Capture encryptor once per table (null when table is not encrypted)
                ITextStreamCrypto encryptor = its.Encryption > 0
                    ? itran._transactionUnit.TransactionsCoordinator._engine.Configuration.TextSearchConfig.TextEncryptor
                    : null;

                int wordsPerBlock = itran._transactionUnit.TransactionsCoordinator._engine.Configuration.TextSearchConfig.QuantityOfWordsInBlock;
                if (wordsPerBlock < 1)
                    throw new InvalidOperationException("DBreeze.TextSearch: QuantityOfWordsInBlock must be positive");

                var changes = new Dictionary<string, WordChange>(StringComparer.Ordinal);
                var newWordReferences = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);

                Func<string, bool, WordChange> getChange = delegate(string word, bool createIfMissing)
                {
                    WordChange existingChange;
                    if (changes.TryGetValue(word, out existingChange))
                        return existingChange;

                    byte[] wordValue = null;
                    WordInDocs migratedDefinition = null;
                    bool wordExists = its.MigratedWords != null && its.MigratedWords.TryGetValue(word, out migratedDefinition);
                    if (!wordExists && encryptor != null)
                    {
                        Row<byte[], byte[]> row = its.words.Select<byte[], byte[]>(encryptor.TextEncrypt(word), true);
                        wordExists = row.Exists;
                        if (wordExists)
                            wordValue = row.Value;
                    }
                    else if (!wordExists)
                    {
                        Row<string, byte[]> row = its.words.Select<string, byte[]>(word, true);
                        wordExists = row.Exists;
                        if (wordExists)
                            wordValue = row.Value;
                    }

                    if (!wordExists && !createIfMissing)
                        return null;

                    WordInDocs definition;
                    if (wordExists)
                        definition = migratedDefinition ?? ReadWordReference(wordValue);
                    else
                    {
                        definition = new WordInDocs { IsNew = true };
                        its.numberInBlock = checked(its.numberInBlock + 1);
                        if (its.numberInBlock > (uint)wordsPerBlock)
                        {
                            its.currentBlock = checked(its.currentBlock + 1);
                            its.numberInBlock = 1;
                        }

                        definition.BlockId = its.currentBlock;
                        definition.NumberInBlock = its.numberInBlock;
                        newWordReferences[word] = CreateWordReference(definition.BlockId, definition.NumberInBlock);
                        if (newWordReferences.Count > NewWordReferenceFlushThreshold)
                            FlushNewWordReferences(its.words, newWordReferences, encryptor);
                    }

                    var change = new WordChange { Definition = definition };
                    changes.Add(word, change);
                    return change;
                };

                int[] changedDocumentIds = new int[its.ChangedDocIds.Count];
                its.ChangedDocIds.CopyTo(changedDocumentIds);
                Array.Sort(changedDocumentIds);
                bool consumed = false;

                for (int documentIndex = 0; documentIndex < changedDocumentIds.Length; documentIndex++)
                {
                    int docId = changedDocumentIds[documentIndex];
                    // Journal entries identify a document, not a particular
                    // revision. An earlier batch may already have consumed it.
                    byte[] pendingKey = CreateSearchablesKey(docId, 1);
                    var pending = its.srch.Select<byte[], byte[]>(pendingKey);
                    if (!pending.Exists) continue;
                    consumed = true;

                    byte[] currentKey = CreateSearchablesKey(docId, 0);
                    byte[] oldSrch = its.srch.Select<byte[], byte[]>(currentKey).Value;
                    byte[] newSrch = pending.Value;
                    HashSet<string> oldWords = GetSearchablesFromByteArray_AsHashSet(oldSrch, encryptor);
                    HashSet<string> newWords = GetSearchablesFromByteArray_AsHashSet(newSrch, encryptor);

                    foreach (string word in oldWords)
                    {
                        if (newWords.Contains(word))
                            continue;
                        WordChange change = getChange(word, false);
                        if (change != null)
                            change.RemoveFrom.Add(docId);
                    }

                    foreach (string word in newWords)
                    {
                        if (!oldWords.Contains(word))
                            getChange(word, true).AddTo.Add(docId);
                    }

                    its.srch.RemoveKey<byte[]>(pendingKey);
                    its.srch.Insert<byte[], byte[]>(currentKey, newSrch);
                }

                // A replay of already applied work must not advance the
                // indexing timestamp. Keep the existing empty-table setup.
                if (!consumed && changedDocumentIds.Length != 0) continue;
                FlushNewWordReferences(its.words, newWordReferences, encryptor);

                var orderedChanges = new List<KeyValuePair<string, WordChange>>(changes);
                orderedChanges.Sort(delegate(KeyValuePair<string, WordChange> left, KeyValuePair<string, WordChange> right)
                {
                    int comparison = left.Value.Definition.BlockId.CompareTo(right.Value.Definition.BlockId);
                    if (comparison == 0)
                        comparison = left.Value.Definition.NumberInBlock.CompareTo(right.Value.Definition.NumberInBlock);
                    if (comparison == 0)
                        comparison = StringComparer.Ordinal.Compare(left.Key, right.Key);
                    return comparison;
                });

                var block = new Dictionary<uint, byte[]>();
                uint loadedBlockId = 0;
                int loadedBlockCapacity = 0;
                int minimalBlockReserve = itran._transactionUnit.TransactionsCoordinator._engine.Configuration.TextSearchConfig.MinimalBlockReservInBytes;

                for (int changeIndex = 0; changeIndex < orderedChanges.Count; changeIndex++)
                {
                    KeyValuePair<string, WordChange> entry = orderedChanges[changeIndex];
                    WordInDocs definition = entry.Value.Definition;
                    if (definition.BlockId != loadedBlockId)
                    {
                        if (loadedBlockId != 0)
                            SaveBlock(its.blocks, loadedBlockId, block, loadedBlockCapacity, minimalBlockReserve);
                        loadedBlockId = definition.BlockId;
                        byte[] migratedBlock = null;
                        if (its.MigratedBlocks != null)
                            its.MigratedBlocks.TryGetValue(loadedBlockId, out migratedBlock);
                        LoadBlock(its.blocks, loadedBlockId, migratedBlock, block, out loadedBlockCapacity);
                    }

                    WABI bitmap = ReadBitmap(block, definition);
                    bitmap.Add(entry.Value.AddTo, true);
                    bitmap.Add(entry.Value.RemoveFrom, false);

                    if (bitmap.IsEmpty)
                    {
                        block.Remove(definition.NumberInBlock);
                        if (encryptor != null)
                            its.words.RemoveKey<byte[]>(encryptor.TextEncrypt(entry.Key));
                        else
                            its.words.RemoveKey<string>(entry.Key);
                    }
                    else
                        block[definition.NumberInBlock] = bitmap.GetCompressedByteArray();
                }

                if (loadedBlockId != 0)
                    SaveBlock(its.blocks, loadedBlockId, block, loadedBlockCapacity, minimalBlockReserve);

                itran.Insert<int, uint>(tbl.Key, 11, its.currentBlock);
                itran.Insert<int, uint>(tbl.Key, 12, its.numberInBlock);

                //Setting last indexing time
                itran.Insert<byte, byte[]>(tbl.Key, 4, btUdtStart);

            }//eo foreach tablesToIndex            
        }

        internal static void CheckRecoveredTask(Transaction tx, string name, ITS table)
        {
            // The worker has synchronized the entire batch. Check the two ID
            // mappings and the local marker before acquiring any writable slot.
            var reverse = tx.SelectTable<byte>(name, 2, 0);
            var forward = tx.SelectTable<byte>(name, 1, 0);
            var searchables = tx.SelectTable<byte>(name, 3, 0);
            bool pending = false;
            foreach (int id in table.ChangedDocIds)
            {
                byte[] external = reverse.Select<int, byte[]>(id).Value;
                if (external == null || forward.Select<byte[], int>(external).Value != id)
                    throw new TextDeferredIndexer.UnboundTaskException(name);
                if (searchables.Select<byte[], byte[]>(CreateSearchablesKey(id, 1)).Exists)
                    pending = true;
                else if (!searchables.Select<byte[], byte[]>(CreateSearchablesKey(id, 0)).Exists)
                    throw new TextDeferredIndexer.UnboundTaskException(name);
            }
            if (pending)
            {
                CheckIndexSlot(tx, name, 10);
                CheckIndexSlot(tx, name, 20);
            }
            table.AlreadyIndexed = !pending;
        }

        private static void CheckIndexSlot(Transaction tx, string name, byte key)
        {
            var row = tx.Select<byte, byte[]>(name, key);
            const int size = Storage.TrieSettings.DefaultRootSize;
            if (row.Exists && row.GetValuePart(0, size)?.Length != size)
                throw new TextDeferredIndexer.UnboundTaskException(name);
        }

        static byte[] CreateSearchablesKey(int documentId, byte marker)
        {
            byte[] result = new byte[5];
            // DBreeze's sortable Int32 encoding flips the sign bit before writing big-endian.
            WriteUInt32BigEndian(result, 0, unchecked((uint)(documentId ^ Int32.MinValue)));
            result[4] = marker;
            return result;
        }

        static byte[] CreateWordReference(uint blockId, uint numberInBlock)
        {
            byte[] result = new byte[8];
            WriteUInt32BigEndian(result, 0, blockId);
            WriteUInt32BigEndian(result, 4, numberInBlock);
            return result;
        }

        internal static void LoadBlock(NestedTable blocks, uint blockId, byte[] prefetched, Dictionary<uint, byte[]> block, out int existingCapacity)
        {
            block.Clear();
            byte[] stored = prefetched ?? blocks.Select<uint, byte[]>(blockId).Value;
            existingCapacity = stored == null ? 0 : stored.Length;
            if (stored == null)
                return;
            DecodeBlock(stored, block);
        }

        // Keep only the last query block. Published dictionaries are read-only:
        // ReadBitmap constructs a WABI with its own bytes. Indexing uses a
        // separate mutable dictionary, never this entry.
        private sealed class QueryBlock
        {
            internal readonly string Table;
            internal readonly uint Id;
            internal readonly int Encryption;
            internal readonly bool Padded;
            internal readonly byte[] Payload;
            internal readonly Dictionary<uint, byte[]> Slots;

            internal QueryBlock(string table, uint id, int encryption, byte[] payload, Dictionary<uint, byte[]> slots, int capacity)
            {
                Table = table;
                Id = id;
                Encryption = encryption;
                Payload = payload;
                Slots = slots;
                Padded = capacity - 4 - payload.Length >= 4096;
            }
        }

        private volatile QueryBlock _queryBlock;
        internal void ClearQueryBlock() => _queryBlock = null;

        private static bool CanRetainBlock(int payloadLength, Dictionary<uint, byte[]> block)
        {
            // Reserve space for both dictionary arrays, unused capacity and
            // object headers. Larger blocks remain valid for the current query.
            long available = 2 * 1024 * 1024 - 512L - payloadLength - 32L * block.EnsureCapacity(0);
            if (available < 0) return false;
            foreach (byte[] bytes in block.Values)
            {
                available -= 32L + (bytes?.Length ?? 0);
                if (available < 0) return false;
            }
            return true;
        }

        internal static Dictionary<uint, byte[]> ReadQueryBlock(Transaction transaction, string table,
            NestedTable blocks, uint id, int encryption)
        {
            // Always read through the caller's current nested table and
            // visibility scope. Capacity padding is outside the encoded payload.
            TextSearchHandler owner = transaction.tsh;
            QueryBlock last = owner?._queryBlock;
            if (last != null && id == last.Id && table == last.Table && encryption == last.Encryption &&
                last.Padded)
            {
                // Check the header and the entire previous payload in ONE
                // read. A changed size or content needs a fresh full lookup.
                bool lazy = blocks.ValuesLazyLoadingIsOn;
                try
                {
                    blocks.ValuesLazyLoadingIsOn = true;
                    int count = 4 + last.Payload.Length;
                    byte[] frame = blocks.Select<uint, byte[]>(id).GetValuePart(0, (uint)count);
                    if (frame != null && frame.Length == count && ReadInt32BigEndian(frame, 0) == count - 4 &&
                        frame.AsSpan(4).SequenceEqual(last.Payload))
                        return last.Slots;
                }
                finally { blocks.ValuesLazyLoadingIsOn = lazy; }
            }

            byte[] stored = blocks.Select<uint, byte[]>(id).Value;
            int length = stored == null ? 0 : BlockPayloadLength(stored);
            if (last != null && id == last.Id && table == last.Table && encryption == last.Encryption &&
                length == last.Payload.Length && stored.AsSpan(4, length).SequenceEqual(last.Payload))
                return last.Slots;

            var block = new Dictionary<uint, byte[]>();
            if (length == 0) return block;
            byte[] payload = DecodePayload(stored, length, block);
            if (owner != null && CanRetainBlock(length, block))
                owner._queryBlock = new QueryBlock(table, id, encryption, payload, block, stored.Length);
            return block;
        }

        private static int BlockPayloadLength(byte[] stored)
        {
            if (stored.Length < 4)
                throw new InvalidDataException("DBreeze.TextSearch: invalid bitmap block header");

            int payloadLength = ReadInt32BigEndian(stored, 0);
            if (payloadLength < 0 || payloadLength > stored.Length - 4)
                throw new InvalidDataException("DBreeze.TextSearch: invalid bitmap block length");
            return payloadLength;
        }

        static void DecodeBlock(byte[] stored, Dictionary<uint, byte[]> block)
        {
            int length = BlockPayloadLength(stored);
            if (length != 0) DecodePayload(stored, length, block);
        }

        private static byte[] DecodePayload(byte[] stored, int length, Dictionary<uint, byte[]> block)
        {
            byte[] payload = stored.AsSpan(4, length).ToArray();
            payload.Decode_DICT_PROTO_UINT_BYTEARRAY(block, Compression.eCompressionMethod.Gzip);
            return payload;
        }

        static void SaveBlock(NestedTable blocks, uint blockId, Dictionary<uint, byte[]> block, int existingCapacity, int minimalReserve)
        {
            if (block.Count == 0)
            {
                blocks.RemoveKey<uint>(blockId);
                return;
            }

            byte[] payload = block.Encode_DICT_PROTO_UINT_BYTEARRAY(Compression.eCompressionMethod.Gzip);
            int required = checked(payload.Length + 4);
            int minimum = Math.Max(4, minimalReserve);
            int capacity;
            if (existingCapacity < required)
            {
                int doubled = existingCapacity <= 0 || existingCapacity > Int32.MaxValue / 2
                    ? required
                    : existingCapacity * 2;
                capacity = Math.Max(minimum, Math.Max(required, doubled));
            }
            else if (existingCapacity > minimum && required <= existingCapacity / 4)
            {
                int doubledRequired = required > Int32.MaxValue / 2 ? required : required * 2;
                capacity = Math.Max(minimum, doubledRequired);
            }
            else
                capacity = Math.Max(minimum, existingCapacity);

            if (capacity < required)
                capacity = required;

            byte[] stored = new byte[capacity];
            WriteInt32BigEndian(stored, 0, payload.Length);
            Buffer.BlockCopy(payload, 0, stored, 4, payload.Length);
            blocks.Insert<uint, byte[]>(blockId, stored);
        }

        static uint ReadUInt32BigEndian(byte[] value, int offset)
        {
            return BinaryPrimitives.ReadUInt32BigEndian(value.AsSpan(offset, sizeof(uint)));
        }

        static int ReadInt32BigEndian(byte[] value, int offset)
        {
            return unchecked((int)(ReadUInt32BigEndian(value, offset) ^ 0x80000000u));
        }

        static void WriteUInt32BigEndian(byte[] value, int offset, uint number)
        {
            BinaryPrimitives.WriteUInt32BigEndian(value.AsSpan(offset, sizeof(uint)), number);
        }

        static void WriteInt32BigEndian(byte[] value, int offset, int number)
        {
            WriteUInt32BigEndian(value, offset, unchecked((uint)(number ^ Int32.MinValue)));
        }

        #region "Converters"
        /// <summary>
        /// Converter from searchbales to byte[]
        /// </summary>
        /// <param name="searchables"></param>
        /// <returns></returns>
        byte[] GetByteArrayFromSearchbles(string searchables, ITextStreamCrypto encryptor)
        {
            if(encryptor != null)
                return encryptor.TextEncrypt(searchables).GZip_Compress();

            return searchables.To_UTF8Bytes().GZip_Compress();
        }

        /// <summary>
        /// Converter from byte[] searchables.
        /// </summary>
        /// <param name="searchables"></param>
        /// <returns></returns>
        string GetSearchablesFromByteArray(byte[] searchables, ITextStreamCrypto encryptor)
        {
            if (searchables == null)
                return String.Empty;

            if (encryptor != null)
                return encryptor.TextDecrypt(searchables.GZip_Decompress());

            return searchables.GZip_Decompress().ToUTF8String();
        }
        
        /// <summary>
        /// 
        /// </summary>
        /// <param name="searchables"></param>
        /// <returns></returns>
        HashSet<string> GetSearchablesFromByteArray_AsHashSet(byte[] searchables, ITextStreamCrypto encryptor)
        {
            HashSet<string> res = new HashSet<string>(StringComparer.Ordinal);

            string r = GetSearchablesFromByteArray(searchables, encryptor);
            if (String.IsNullOrEmpty(r))
                return res;

            ReadOnlySpan<char> text = r.AsSpan();
            int start = 0;
            while (start < text.Length)
            {
                while (start < text.Length && text[start] == ' ')
                    start++;
                if (start == text.Length)
                    break;

                int end = text.Slice(start).IndexOf(' ');
                if (end < 0)
                    end = text.Length;
                else
                    end += start;
                res.Add(text.Slice(start, end - start).ToString());
                start = end + 1;
            }
            return res;
        }

        #endregion

        /// <summary>
        /// Returns null in case of notfound anything or what ever
        /// </summary>
        /// <param name="containsWords"></param>
        /// <param name="fullMatchWords"></param>
        /// <param name="containsMinimalLength"></param>
        /// <param name="maxWordSize">Taken from configuration. Default is 50. word separated by spaces</param>
        /// <returns></returns>
        SortedSet<string> GetWordsDefinitionFromText(string containsWords, string fullMatchWords, int containsMinimalLength, int maxWordSize)
        {
            var words = new SortedSet<string>(StringComparer.Ordinal);
            containsWords = containsWords ?? String.Empty;
            fullMatchWords = fullMatchWords ?? String.Empty;

            if (containsMinimalLength < 3)
                containsMinimalLength = 3;
            if (maxWordSize < 1)
                throw new ArgumentOutOfRangeException("maxWordSize", "MaximalWordSize must be positive");

            ReadOnlySpan<char> exactText = fullMatchWords.AsSpan();
            int exactStart = 0;
            while (exactStart < exactText.Length)
            {
                while (exactStart < exactText.Length && exactText[exactStart] == ' ')
                    exactStart++;
                if (exactStart == exactText.Length)
                    break;

                int exactEnd = exactText.Slice(exactStart).IndexOf(' ');
                if (exactEnd < 0)
                    exactEnd = exactText.Length;
                else
                    exactEnd += exactStart;
                int exactLength = exactEnd - exactStart;
                if (exactLength >= containsMinimalLength)
                    words.Add(StoredWord(exactText.Slice(exactStart, exactLength)));
                exactStart = exactEnd + 1;
            }

            if (containsWords.Length == 0)
                return words;

            ReadOnlySpan<char> containsText = containsWords.AsSpan();
            int tokenStart = 0;
            while (tokenStart < containsText.Length)
            {
                while (tokenStart < containsText.Length && containsText[tokenStart] == ' ')
                    tokenStart++;
                if (tokenStart == containsText.Length)
                    break;

                int tokenEnd = containsText.Slice(tokenStart).IndexOf(' ');
                if (tokenEnd < 0)
                    tokenEnd = containsText.Length;
                else
                    tokenEnd += tokenStart;

                while (tokenStart < tokenEnd)
                {
                    int chunkLength = Math.Min(maxWordSize, tokenEnd - tokenStart);
                    AddWordAndSuffixes(words, containsText.Slice(tokenStart, chunkLength), containsMinimalLength);
                    tokenStart += chunkLength;
                }

                tokenStart = tokenEnd + 1;
            }

            return words;
        }

        // Match the UTF-8 representation used for both pending and indexed words.
        // Leave valid pairs intact. Only malformed input or a split chunk needs repair.
        static string StoredWord(ReadOnlySpan<char> value)
        {
            string word = value.ToString().ToLower();
            int first = word.AsSpan().IndexOfAnyInRange('\uD800', '\uDFFF');
            if (first < 0)
                return word;

            for (int i = first; i < word.Length; i++)
            {
                if (!char.IsSurrogate(word[i]))
                    continue;
                if (char.IsSurrogatePair(word, i))
                    i++;
                else
                    return string.Create(word.Length, (word, i), static (result, state) =>
                    {
                        state.word.AsSpan().CopyTo(result);
                        for (int j = state.i; j < result.Length; j++)
                        {
                            if (char.IsSurrogatePair(state.word, j))
                                j++;
                            else if (char.IsSurrogate(result[j]))
                                result[j] = '\uFFFD';
                        }
                    });
            }
            return word;
        }

        static void AddWordAndSuffixes(SortedSet<string> words, ReadOnlySpan<char> value, int minimalLength)
        {
            if (value.Length < minimalLength)
                return;

            string word = StoredWord(value);
            words.Add(word);
            int suffixCount = word.Length - minimalLength;
            for (int i = 1; i <= suffixCount; i++)
            {
                // Suffix offsets count UTF-16 units, including the second unit of a pair.
                words.Add(char.IsLowSurrogate(word[i])
                    ? string.Concat("\uFFFD", word.AsSpan(i + 1))
                    : word.Substring(i));
            }
        }

             
        ///// <summary>
        ///// 
        ///// </summary>
        ///// <param name="searchKeywords"></param>
        ///// <param name="useContainsLogic"></param>
        ///// <param name="wordsList"></param>
        //internal void WordsPrepare(string searchKeywords, bool useContainsLogic, ref HashSet<string> wordsList)
        //{
        //    try
        //    {
        //        if (wordsList == null)
        //            wordsList = new HashSet<string>();

        //        if (!useContainsLogic)
        //        {
        //            foreach (var wrd in searchKeywords.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Where(r=>r.Length >= 2))
        //                wordsList.Add(" " + wrd);

        //            return;
        //        }

        //        StringBuilder sb = new StringBuilder();               
        //        string word = String.Empty;
                
        //        //NO REVIEW
        //        foreach (var c in searchKeywords)
        //        {
        //            if (c == ' ')
        //            {
        //                if (sb.Length >= 2)
        //                {
        //                    word = sb.ToString().ToLower();
        //                    if (!wordsList.Contains(word))
        //                        wordsList.Add(word);
        //                }

        //                if (sb.Length > 0)
        //                    sb.Remove(0, sb.Length);
        //            }
        //            else
        //                sb.Append(c);
        //        }

        //        //Handling last word
        //        {
        //            if (sb.Length >= 2)
        //            {
        //                word = sb.ToString().ToLower();
        //                if (!wordsList.Contains(word))
        //                    wordsList.Add(word);
        //            }

        //            if (sb.Length > 0)
        //                sb.Remove(0, sb.Length);
        //        }

        //        return;
        //    }
        //    catch (Exception ex)
        //    {
        //        throw ex;
        //    }
        //}

        ///// <summary>
        ///// Contains logic
        ///// </summary>
        ///// <param name="searchKeywords"></param>
        ///// <returns></returns>
        //internal HashSet<string> PrepareSearchKeyWords(string searchKeywords)
        //{
        //    try
        //    {
        //        StringBuilder sb = new StringBuilder();
        //        HashSet<string> words = new HashSet<string>();
        //        string word = String.Empty;


        //        Action processWord = () =>
        //        {                    
        //            if (sb.Length >= 2)
        //            {
        //                word = sb.ToString().ToLower();
        //                if (!words.Contains(word))
        //                    words.Add(word);
        //            }

        //            if (sb.Length > 0)
        //                sb.Remove(0, sb.Length);
        //            //sb.Clear();
        //        };


        //        //NO REVIEW
        //        foreach (var c in searchKeywords)
        //        {
        //            if (c == ' ')
        //                processWord();
        //            else 
        //                sb.Append(c);
        //        }


        //        //WITH REVIEW START
        //        //foreach (var c in searchKeywords)
        //        //{
        //        //    if (c == '-' || c == '@')   //Complex names or email address inside
        //        //        continue;

        //        //    if (Char.IsLetterOrDigit(c) || Char.IsSymbol(c))
        //        //    {
        //        //        sb.Append(c);
        //        //    }
        //        //    else
        //        //    {
        //        //        processWord();
        //        //    }
        //        //}
        //        //WITH REVIEW STOP

        //        //Handling last word
        //        processWord();

        //        return words;
        //    }
        //    catch (Exception ex)
        //    {
        //        throw ex;
        //    }
        //}


        /// <summary>
        /// Migrates a non-encrypted TextSearch table to a new encrypted TextSearch table.
        /// <para>The encryptor must be configured in Configuration.TextSearchConfig.TextEncryptor before calling.</para>
        /// <para>After migration the new table is immediately usable in encrypted mode.</para>
        /// <para>The old table is left untouched — the caller may drop it if no longer needed.</para>
        /// </summary>
        /// <param name="oldTableName">Source non-encrypted table name.</param>
        /// <param name="newTableName">Destination encrypted table name (must differ from oldTableName).</param>
        public void MigrateTextSearchTableToEncrypted(string oldTableName, string newTableName)
        {
            if (string.IsNullOrEmpty(oldTableName) || string.IsNullOrEmpty(newTableName))
                throw new ArgumentException("oldTableName and newTableName must be specified");

            if (oldTableName.Equals(newTableName, StringComparison.Ordinal))
                throw new ArgumentException("oldTableName and newTableName must be different");

            ITextStreamCrypto encryptor = tran._transactionUnit.TransactionsCoordinator._engine.Configuration.TextSearchConfig.TextEncryptor;
            if (encryptor == null)
                throw new Exception("Encryptor is null (Configuration.TextSearchConfig.TextEncryptor). Set it up with your keys before migrating.");

            Row<byte, int> sourceEncryption = tran.Select<byte, int>(oldTableName, 14);
            if (sourceEncryption.Exists && sourceEncryption.Value != 0)
                throw new InvalidOperationException("DBreeze.TextSearch migration source must be a non-encrypted table.");

            if (tran.Count(newTableName) != 0)
                throw new InvalidOperationException("DBreeze.TextSearch migration destination must be empty.");

            // ── Read-only nested tables from the old (plain) table ──────────────
            NestedTable oldE2i    = tran.SelectTable<byte>(oldTableName, 1, 0);
            NestedTable oldI2e    = tran.SelectTable<byte>(oldTableName, 2, 0);
            NestedTable oldSrch   = tran.SelectTable<byte>(oldTableName, 3, 0);
            NestedTable oldBlocks = tran.SelectTable<byte>(oldTableName, 10, 0);
            NestedTable oldWords  = tran.SelectTable<byte>(oldTableName, 20, 0);

            oldE2i.ValuesLazyLoadingIsOn    = false;
            oldI2e.ValuesLazyLoadingIsOn    = false;
            oldSrch.ValuesLazyLoadingIsOn   = false;
            oldBlocks.ValuesLazyLoadingIsOn = false;
            oldWords.ValuesLazyLoadingIsOn  = false;

            // ── Read scalar config from old table ────────────────────────────────
            var oldLastIndexed  = tran.Select<byte, byte[]>(oldTableName, 4);
            var oldCurrentBlock = tran.Select<int, uint>(oldTableName, 11);
            var oldNumberInBlock= tran.Select<int, uint>(oldTableName, 12);

            EnsureIndexUpdateComplete();
            _indexUpdateIncomplete = true;
            // ── Write nested tables into the new (encrypted) table ───────────────
            NestedTable newE2i    = tran.InsertTable<byte>(newTableName, 1, 0);
            NestedTable newI2e    = tran.InsertTable<byte>(newTableName, 2, 0);
            NestedTable newSrch   = tran.InsertTable<byte>(newTableName, 3, 0);
            NestedTable newBlocks = tran.InsertTable<byte>(newTableName, 10, 0);
            NestedTable newWords  = tran.InsertTable<byte>(newTableName, 20, 0);

            newE2i.ValuesLazyLoadingIsOn    = false;
            newI2e.ValuesLazyLoadingIsOn    = false;
            newSrch.ValuesLazyLoadingIsOn   = false;
            newBlocks.ValuesLazyLoadingIsOn = false;
            newWords.ValuesLazyLoadingIsOn  = false;

            // 1. Copy document ID mappings as-is (no encryption needed for ID maps)
            foreach (var row in oldE2i.SelectForward<byte[], int>())
                newE2i.Insert<byte[], int>(row.Key, row.Value);

            foreach (var row in oldI2e.SelectForward<int, byte[]>())
                newI2e.Insert<int, byte[]>(row.Key, row.Value);

            // 2. Copy scalar config as-is
            tran.Insert<byte, byte[]>(newTableName, 4,
                oldLastIndexed.Exists ? oldLastIndexed.Value : DateTime.MinValue.Ticks.To_8_bytes_array_BigEndian());

            tran.Insert<int, uint>(newTableName, 11,
                oldCurrentBlock.Exists ? oldCurrentBlock.Value : 1u);

            tran.Insert<int, uint>(newTableName, 12,
                oldNumberInBlock.Exists ? oldNumberInBlock.Value : 0u);

            // 3. Mark new table as encrypted (mode 1 = ITextStreamCrypto)
            tran.Insert<byte, int>(newTableName, 14, 1);

            // 4. Copy bitmap blocks as-is
            //    Blocks contain WAH-compressed bitmaps keyed by internal integer positions — no word text inside.
            var migratedBlocks = new Dictionary<uint, byte[]>();
            var positions = new HashSet<ulong>();
            var block = new Dictionary<uint, byte[]>();
            foreach (var row in oldBlocks.SelectForward<uint, byte[]>())
            {
                // Check the copied slots once per block, even with no pending edits.
                byte[] stored = row.Value;
                if (stored == null)
                    throw new InvalidDataException("DBreeze.TextSearch: missing source bitmap block");
                block.Clear();
                DecodeBlock(stored, block);
                foreach (var slot in block)
                {
                    WABI.ValidateStored(slot.Value);
                    positions.Add(((ulong)row.Key << 32) | slot.Key);
                }
                newBlocks.Insert<uint, byte[]>(row.Key, stored);
                migratedBlocks[row.Key] = stored;
            }

            // 5. Migrate searchables (key 3): re-encrypt the plain-text word list per document.
            //    Storage format: key = internalDocId[4 bytes] + marker[1 byte] (0=current, 1=pending)
            //    Value (non-encrypted): GZip( UTF-8 bytes of "word1 word2 word3 ..." )
            //    Value (encrypted):     GZip( encryptor.TextEncrypt("word1 word2 word3 ...") )
            var pendingDocumentIds = new HashSet<int>();
            foreach (var row in oldSrch.SelectForward<byte[], byte[]>())
            {
                if (row.Key == null || row.Key.Length != 5 || (row.Key[4] != 0 && row.Key[4] != 1))
                    throw new InvalidDataException("DBreeze.TextSearch: invalid searchables key during migration");
                if (row.Key[4] == 1)
                    pendingDocumentIds.Add(row.Key.Substring(0, 4).To_Int32_BigEndian());

                if (row.Value == null || row.Value.Length == 0)
                {
                    newSrch.Insert<byte[], byte[]>(row.Key, row.Value);
                    continue;
                }
                 
                // Decompress and decrypt from plain UTF-8, then re-encrypt
                string plainText = row.Value.GZip_Decompress().ToUTF8String();
                byte[] reEncrypted = encryptor.TextEncrypt(plainText).GZip_Compress();
                newSrch.Insert<byte[], byte[]>(row.Key, reEncrypted);
            }

            // 6. Migrate word index (key 20): re-key each entry using encrypted byte[] key.
            //    Old table: Insert<string, byte[]>(word, blockRef)
            //    New table: Insert<byte[], byte[]>(encryptor.TextEncrypt(word), blockRef)
            // Only pending work needs the full word lookup after the copy.
            var migratedWords = pendingDocumentIds.Count == 0
                ? null : new Dictionary<string, WordInDocs>(StringComparer.Ordinal);
            foreach (var row in oldWords.SelectForward<string, byte[]>())
            {
                byte[] reference = row.Value;
                ulong position = ReadPosition(reference);
                if (!positions.Remove(position))
                    throw new InvalidDataException($"DBreeze.TextSearch: missing or duplicate source slot {position >> 32}/{(uint)position}");
                newWords.Insert<byte[], byte[]>(encryptor.TextEncrypt(row.Key), reference);
                if (migratedWords != null)
                    migratedWords[row.Key] = WordAt(position);
            }

            // A pending row is not part of the copied bitmap yet. Index it now so the migrated
            // table is immediately consistent and does not depend on the source's deferred queue.
            if (pendingDocumentIds.Count != 0)
            {
                var migratedTable = new ITS
                {
                    srch = newSrch,
                    blocks = newBlocks,
                    words = newWords,
                    currentBlock = oldCurrentBlock.Exists ? oldCurrentBlock.Value : 1u,
                    numberInBlock = oldNumberInBlock.Exists ? oldNumberInBlock.Value : 0u,
                    Encryption = 1,
                    ChangedDocIds = pendingDocumentIds,
                    MigratedWords = migratedWords,
                    MigratedBlocks = migratedBlocks,
                };
                var tablesToIndex = new Dictionary<string, ITS>(StringComparer.Ordinal);
                tablesToIndex.Add(newTableName, migratedTable);
                DoIndexing(tran, tablesToIndex);
            }
            _indexUpdateIncomplete = false;
        }

    }//eoc
}
