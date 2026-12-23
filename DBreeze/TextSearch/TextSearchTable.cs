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
using DBreeze.DataTypes;

namespace DBreeze.TextSearch
{
    /// <summary>
    /// Manager for word aligned bitmap indexes
    /// </summary>
    public partial class TextSearchTable
    {
        /// <summary>
        /// 
        /// </summary>
        Transactions.Transaction _tran = null;
        string _tableName = String.Empty;
         
        /// <summary>
        /// Limit dictionary entries visited per prefix in stored key order. Default is 1000.
        /// </summary>
        public int NoisyQuantity = 1000;
        /// <summary>
        /// Set when a prefix reaches the limit, including an exact count match.
        /// </summary>
        public bool SearchCriteriaIsNoisy = false;

#if DBREEZE_WABI_QUERY
        /// <summary>Inclusive external byte key at the start of the range. Higher bound when descending.</summary>
        public byte[] ExternalDocumentIdStart = null;
        /// <summary>Inclusive external byte key at the end of the range. Lower bound when descending.</summary>
        public byte[] ExternalDocumentIdStop = null;
        /// <summary>Return matching documents in reverse order of initial insertion by default.</summary>
        public bool Descending = true;
#else
        /// <summary>
        /// If not null limits the search range of the documents.
        /// ExternalDocumentID will be converted into InternalID and will be used as a ranges start
        /// </summary>
        public byte[] ExternalDocumentIdStart = null;
        /// <summary>
        /// If not null limits the search range of the documents.
        /// ExternalDocumentID will be converted into InternalID and will be used as a ranges stop
        /// </summary>
        public byte[] ExternalDocumentIdStop = null;
        /// <summary>
        /// Default found documents will be returned descending (last added document first)
        /// </summary>
        public bool Descending = true;
        /// <summary>
        /// Converted ExternalDocumentIdStart
        /// </summary>
        internal int DocIdA = 0;
        /// <summary>
        /// Converted ExternalDocumentIdStop
        /// </summary>
        internal int DocIdZ = 0;

        /// <summary>
        /// Resolves external bounds once per query enumeration. False means that the requested
        /// interval does not intersect any external document id.
        /// </summary>
        internal bool ResolveDocumentRange()
        {
            DocIdA = 0;
            DocIdZ = 0;

            if (ExternalDocumentIdStart == null && ExternalDocumentIdStop == null)
                return true;

            if (e2i == null)
                return false;

            DBreeze.DataTypes.Row<byte[], int> startRow;
            DBreeze.DataTypes.Row<byte[], int> stopRow;

            if (Descending)
            {
                startRow = ExternalDocumentIdStart == null
                    ? e2i.Max<byte[], int>()
                    : e2i.SelectBackwardStartFrom<byte[], int>(ExternalDocumentIdStart, true).FirstOrDefault();
                stopRow = ExternalDocumentIdStop == null
                    ? e2i.Min<byte[], int>()
                    : e2i.SelectForwardStartFrom<byte[], int>(ExternalDocumentIdStop, true).FirstOrDefault();
            }
            else
            {
                startRow = ExternalDocumentIdStart == null
                    ? e2i.Min<byte[], int>()
                    : e2i.SelectForwardStartFrom<byte[], int>(ExternalDocumentIdStart, true).FirstOrDefault();
                stopRow = ExternalDocumentIdStop == null
                    ? e2i.Max<byte[], int>()
                    : e2i.SelectBackwardStartFrom<byte[], int>(ExternalDocumentIdStop, true).FirstOrDefault();
            }

            if (startRow == null || stopRow == null || !startRow.Exists || !stopRow.Exists)
                return false;

            DocIdA = startRow.Value;
            DocIdZ = stopRow.Value;
            return Descending ? DocIdA >= DocIdZ : DocIdA <= DocIdZ;
        }


#endif
        internal NestedTable tbWords = null;
        internal NestedTable tbBlocks = null;
        internal NestedTable i2e = null;
        internal NestedTable e2i = null;

        int Encryption = 0;
        ITextStreamCrypto Encryptor = null;

        internal Dictionary <string, TextSearchHandler.WordInDocs> RealWords = new Dictionary<string, TextSearchHandler.WordInDocs>();
        /// <summary>
        /// Second preparation layer after parsing. After this layer we grab words from db and put into real words
        /// </summary>
        internal Dictionary<string, PureWordDef> PureWords = new Dictionary<string, PureWordDef>();

        internal class PureWordDef
        {
            public bool FullMatch { get; set; } = false;
            public bool Processed { get; set; } = false;
            /// <summary>
            /// In case if word must be searched using contains logic in db can be StartsWith echoes
            /// </summary>
            public HashSet<string> StartsWith = new HashSet<string>();
        }
                
        internal Dictionary<int, SBlock> Blocks = new Dictionary<int, SBlock>();
        internal int cntBlockId = 1;

        internal bool toComputeWordsOrigin = true;

        /// <summary>
        /// 
        /// </summary>
        /// <param name="tran"></param>
        /// <param name="tableName"></param>
        public TextSearchTable(Transactions.Transaction tran, string tableName)
        {
            if (tran == null || String.IsNullOrEmpty(tableName))
                throw new Exception("DBreeze.TextSearch.TextSearchTable constructor: transaction or tableName is not supplied");

            this._tran = tran;
            this._tableName = tableName;
        }

        /// <summary>
        /// 
        /// </summary>
        internal void ComputeWordsOrigin()
        {
            if (!toComputeWordsOrigin)
                return;

            //this.SearchCriteriaIsNoisy = false;

            if (this.tbWords == null)
            {
                if (this._tran == null || String.IsNullOrEmpty(this._tableName))
                    throw new Exception("DBreeze.TextSearch.TextSearchTable.ComputeWordsOrigin: transaction is not initialzed");

                this.tbWords = this._tran.SelectTable<byte>(this._tableName, 20, 0);
                this.tbWords.ValuesLazyLoadingIsOn = false;
            }

            if (this.tbBlocks == null)
            {
                this.tbBlocks = this._tran.SelectTable<byte>(this._tableName, 10, 0);
                this.tbBlocks.ValuesLazyLoadingIsOn = false;
            }

            if (this.i2e == null)
            {
                i2e = this._tran.SelectTable<byte>(this._tableName, 2, 0);
                i2e.ValuesLazyLoadingIsOn = false;
            }

#if !DBREEZE_WABI_QUERY
            if (this.e2i == null && (ExternalDocumentIdStart != null || ExternalDocumentIdStop != null))
            {
                e2i = this._tran.SelectTable<byte>(this._tableName, 1, 0);
                e2i.ValuesLazyLoadingIsOn = false;
            }
#endif

            var encrRow = this._tran.Select<byte, int>(this._tableName, 14);
            if (encrRow.Exists)
            {
                this.Encryption = encrRow.Value;
                if (this.Encryption > 0)
                {
                    this.Encryptor = this._tran._transactionUnit.TransactionsCoordinator._engine.Configuration.TextSearchConfig.TextEncryptor;

                    if (this.Encryptor == null)
                        throw new Exception($"Encryptor for the text search table {this._tableName} is null (Configuration.TextSearchConfig.TextEncryptor), set it up with your keys");
                }
                 
            }

            ////DEBUG
            //foreach (var dbgWrd in this.tbWords.SelectForward<string,byte[]>())
            //{
            //    Console.WriteLine(dbgWrd.Key);
            //}


#if !DBREEZE_WABI_QUERY
            TextSearchHandler.WordInDocs wid = null;
#endif
            int containsFound = 0;
            HashSet<string> startsWithEchoes = null;

            //possibly to move all RealWords to Pure
            //Resolving pure words
            foreach (var wrd in this.PureWords.Where(r => !r.Value.Processed).OrderBy(r => r.Key))
            {

                if (wrd.Value.FullMatch)
                {
                    if (this.RealWords.ContainsKey(wrd.Key))
                    {
                        wrd.Value.Processed = true;
                        continue;
                    }

#if DBREEZE_WABI_QUERY
                    if (this.Encryption > 0 && this.Encryptor != null)
                    {
                        var row = this.tbWords.Select<byte[], byte[]>(this.Encryptor.TextEncrypt(wrd.Key));
                        if (row.Exists)
                            this.RealWords[wrd.Key] = TextSearchHandler.ReadWordReference(row.Value);
                    }
                    else
                    {
                        var row = this.tbWords.Select<string, byte[]>(wrd.Key);
                        if (row.Exists)
                            this.RealWords[wrd.Key] = TextSearchHandler.ReadWordReference(row.Value);
                    }
#else
                    byte[] rowVal = null;
                    if (this.Encryption > 0 && this.Encryptor != null)
                    {
                        // Encrypted table: key-20 stores byte[] keys (encrypted word)
                        var row2 = this.tbWords.Select<byte[], byte[]>(this.Encryptor.TextEncrypt(wrd.Key));
                        if (row2.Exists)
                            rowVal = row2.Value;
                    }
                    else
                    {
                        var row2 = this.tbWords.Select<string, byte[]>(wrd.Key);
                        if (row2.Exists)
                            rowVal = row2.Value;
                    }

                    if (rowVal != null)
                    {
                        wid = new TextSearchHandler.WordInDocs()
                        {
                            BlockId = rowVal.Substring(0, 4).To_UInt32_BigEndian(),
                            NumberInBlock = rowVal.Substring(4, 4).To_UInt32_BigEndian()
                        };
                        this.RealWords[wrd.Key] = wid;
                    }
#endif
                }
                else
                {
                    //Contains
                    containsFound = 0;
                    startsWithEchoes = new HashSet<string>();

                    if (this.Encryption > 0 && this.Encryptor != null)
                    {
                        // Encrypted table: key-20 stores byte[] keys (encrypted word).
                        // AES-CTR with fixed IV is prefix-preserving, so StartsWith works on encrypted byte[] keys.
                        byte[] encryptedSearchKey = this.Encryptor.TextEncrypt(wrd.Key);
                        foreach (var row1 in this.tbWords.SelectForwardStartsWith<byte[], byte[]>(encryptedSearchKey).Take(this.NoisyQuantity))
                        {
                            containsFound++;

                            // Determine whether this row is the exact match or an echo.
                            // Use the HEX of the encrypted byte[] key as the internal string key for echoes,
                            // and the original plain-text word key for the exact match (so GetPureBlockArrays
                            // can access it via wrd.Key directly).
                            bool isExact = row1.Key.Length == encryptedSearchKey.Length
                                           && row1.Key.SequenceEqual(encryptedSearchKey);
                            string dictKey = isExact ? wrd.Key : row1.Key.ToHexFromByteArray();

                            if (!isExact)
                                startsWithEchoes.Add(dictKey);

                            if (this.RealWords.ContainsKey(dictKey))
                                continue;

#if DBREEZE_WABI_QUERY
                            this.RealWords.Add(dictKey, TextSearchHandler.ReadWordReference(row1.Value));
#else
                            wid = new TextSearchHandler.WordInDocs()
                            {
                                BlockId = row1.Value.Substring(0, 4).To_UInt32_BigEndian(),
                                NumberInBlock = row1.Value.Substring(4, 4).To_UInt32_BigEndian()
                            };
                            this.RealWords.Add(dictKey, wid);
#endif
                        }
                    }
                    else
                    {
                        foreach (var row1 in this.tbWords.SelectForwardStartsWith<string, byte[]>(wrd.Key).Take(this.NoisyQuantity))
                        {
                            containsFound++;

                            if (wrd.Key != row1.Key)
                                startsWithEchoes.Add(row1.Key);

                            if (this.RealWords.ContainsKey(row1.Key))
                                continue;

#if DBREEZE_WABI_QUERY
                            this.RealWords.Add(row1.Key, TextSearchHandler.ReadWordReference(row1.Value));
#else
                            wid = new TextSearchHandler.WordInDocs()
                            {
                                BlockId = row1.Value.Substring(0, 4).To_UInt32_BigEndian(),
                                NumberInBlock = row1.Value.Substring(4, 4).To_UInt32_BigEndian()
                            };

                            this.RealWords.Add(row1.Key, wid);
#endif
                        }
                    }

                    if (startsWithEchoes.Count > 0)
                        wrd.Value.StartsWith = startsWithEchoes;

                    if (containsFound == this.NoisyQuantity)
                        this.SearchCriteriaIsNoisy = true;
                }

                wrd.Value.Processed = true;
            }

            //Getting bitmaps for the non-processed RealWords
            //Getting blocks for the returned words

            uint currentBlockId = 0;
            Dictionary<uint, byte[]> block = null;
#if !DBREEZE_WABI_QUERY
            byte[] btBlock = null;
#endif

            foreach (var wrd in this.RealWords.Where(r => !r.Value.Processed).OrderBy(r => r.Value.BlockId))
            {
                if (currentBlockId != wrd.Value.BlockId)
                {
                    currentBlockId = wrd.Value.BlockId;
#if DBREEZE_WABI_QUERY
                    block ??= new Dictionary<uint, byte[]>();
                    TextSearchHandler.LoadBlock(this.tbBlocks, currentBlockId, null, block, out _);
                }

                wrd.Value.wahArray = TextSearchHandler.ReadBitmap(block, wrd.Value).GetUncompressedByteArray();
#else
                    block = new Dictionary<uint, byte[]>();
                    btBlock = this.tbBlocks.Select<uint, byte[]>(wrd.Value.BlockId).Value;
                    btBlock = btBlock.Substring(4, btBlock.Substring(0, 4).To_Int32_BigEndian());
                    btBlock.Decode_DICT_PROTO_UINT_BYTEARRAY(block, Compression.eCompressionMethod.Gzip);
                }

                wrd.Value.wahArray = new WABI(block[wrd.Value.NumberInBlock]).GetUncompressedByteArray();                
#endif
                wrd.Value.Processed = true;
            }

            toComputeWordsOrigin = false;
        }

        /// <summary>
        /// Generates a logical block: 
        /// var tsm = tran.TextSearch("MyTextSearchTable");
        /// tsm.Block("choose").And(new DBreeze.TextSearch.BlockAnd("pill")).Or(tsm.BlockOr("blue red"))
        /// .GetDocumentIDs
        /// </summary>
        /// <param name="containsWords">space separated words to be used by "contains" logic or startswith if words were stored by full-match logic</param>
        /// <param name="fullMatchWords">space separated words to be used by "full-match" logic</param>
        /// <param name="blockAnd">default value is true, indicating BlockAnd</param>
        /// <param name="ignoreOnEmptyParameters">Block will not be counted in intersection calculations if has empty FullMatch and Contains words</param>
        /// <returns></returns>
        public SBlock Block(string containsWords="", string fullMatchWords = "", bool blockAnd = true, bool ignoreOnEmptyParameters = false)
        {
            return blockAnd ? BlockAnd(containsWords, fullMatchWords, ignoreOnEmptyParameters) : BlockOr(containsWords, fullMatchWords, ignoreOnEmptyParameters);
        }

        /// <summary>
        /// Generates a logical block: 
        /// var tsm = tran.TextSearch("MyTextSearchTable");
        /// tsm.Block("choose").And(new DBreeze.TextSearch.BlockAnd("pill")).Or(tsm.BlockOr("blue red"))
        /// .GetDocumentIDs
        /// </summary>
        /// <param name="containsWords">space separated words to be used by "contains" logic</param>
        /// <param name="fullMatchWords">space separated words to be used by "full-match" logic</param>   
        /// <param name="ignoreOnEmptyParameters">Block will not be counted in intersection calculations if has empty FullMatch and Contains words</param>
        /// <returns></returns>
        public SBlock BlockAnd(string containsWords="", string fullMatchWords="", bool ignoreOnEmptyParameters = false)
        {
            fullMatchWords = String.IsNullOrEmpty(fullMatchWords) ? "" : fullMatchWords;
            containsWords = String.IsNullOrEmpty(containsWords) ? "" : containsWords;
            
            SBlock sb = new BlockAnd()
            {
                _tsm = this,
                InternalBlockOperation = SBlock.eOperation.AND,
                BlockId = this.cntBlockId++,
                IsLogicalBlock = false                
            };
            
            Blocks.Add(sb.BlockId, sb);

            this.WordsPrepare(fullMatchWords.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Where(r => r.Length > 2), true, ref sb.ParsedWords);
            this.WordsPrepare(containsWords.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Where(r => r.Length > 2), false, ref sb.ParsedWords);

            if (ignoreOnEmptyParameters && sb.ParsedWords.Count == 0)
                sb.Ignored = true;

            toComputeWordsOrigin = true;
            return sb;
        }


        /// <summary>
        /// Generates a logical block: 
        /// var tsm = tran.TextSearch("MyTextSearchTable");
        /// tsm.Block("choose").And(new DBreeze.TextSearch.BlockAnd("pill")).Or(tsm.BlockOr("blue red"))
        /// .GetDocumentIDs
        /// </summary>
        /// <param name="containsWords">space separated words to be used by "contains" logic or startswith if words were stored by full-match logic</param>
        /// <param name="fullMatchWords">space separated words to be used by "full-match" logic</param>
        /// <param name="ignoreOnEmptyParameters">Block will not be counted in intersection calculations if has empty FullMatch and Contains words</param>
        /// <returns></returns>
        public SBlock BlockAnd(IEnumerable<string> containsWords, IEnumerable<string> fullMatchWords, bool ignoreOnEmptyParameters = false)
        {
            //SBlock sb = new BlockAnd()
            //{
            //    _tsm = this,
            //    InternalBlockOperation = SBlock.eOperation.AND,
            //    BlockId = this.cntBlockId++,
            //    IsLogicalBlock = false
            //};

            SBlock sb = new BlockAnd()
            {
                _tsm = this,
                InternalBlockOperation = SBlock.eOperation.AND,
                BlockId = this.cntBlockId++,
                IsLogicalBlock = false
            };

            Blocks.Add(sb.BlockId, sb);

            this.WordsPrepare(fullMatchWords, true, ref sb.ParsedWords);
            this.WordsPrepare(containsWords, false, ref sb.ParsedWords);

            if (ignoreOnEmptyParameters && sb.ParsedWords.Count == 0)
                sb.Ignored = true;

            toComputeWordsOrigin = true;
            return sb;
        }


        /// <summary>
        /// Generates a logical block: 
        /// var tsm = tran.TextSearch("MyTextSearchTable");
        /// tsm.Block("choose").And(new DBreeze.TextSearch.BlockAnd("pill")).Or(tsm.BlockOr("blue red"))
        /// .GetDocumentIDs
        /// </summary>
        /// <param name="containsWords">space separated words to be used by "contains" logic or startswith if words were stored by full-match logic</param>
        /// <param name="fullMatchWords">space separated words to be used by "full-match" logic</param>
        /// <param name="ignoreOnEmptyParameters">Block will not be counted in intersection calculations if has empty FullMatch and Contains words</param>
        /// <returns></returns>
        public SBlock BlockOr(string containsWords="", string fullMatchWords="", bool ignoreOnEmptyParameters = false)
        {
            fullMatchWords = String.IsNullOrEmpty(fullMatchWords) ? "" : fullMatchWords;
            containsWords = String.IsNullOrEmpty(containsWords) ? "" : containsWords;

            //SBlock sb = new BlockOr()
            //{
            //    _tsm = this,
            //    InternalBlockOperation = SBlock.eOperation.OR,
            //    BlockId = this.cntBlockId++,
            //    IsLogicalBlock = false
            //};

            SBlock sb = new BlockOr()
            {
                _tsm = this,
                InternalBlockOperation = SBlock.eOperation.OR,
                BlockId = this.cntBlockId++,
                IsLogicalBlock = false
            };

            Blocks.Add(sb.BlockId, sb);
            
            this.WordsPrepare(fullMatchWords.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Where(r => r.Length > 2), true, ref sb.ParsedWords);
            this.WordsPrepare(containsWords.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Where(r => r.Length > 2), false, ref sb.ParsedWords);

            if (ignoreOnEmptyParameters && sb.ParsedWords.Count == 0)
                sb.Ignored = true;

            toComputeWordsOrigin = true;
            return sb;
        }


        /// <summary>
        /// Generates a logical block: 
        /// var tsm = tran.TextSearch("MyTextSearchTable");
        /// tsm.Block("choose").And(new DBreeze.TextSearch.BlockAnd("pill")).Or(tsm.BlockOr("blue red"))
        /// .GetDocumentIDs
        /// </summary>
        /// <param name="containsWords">space separated words to be used by "contains" logic</param>
        /// <param name="fullMatchWords">space separated words to be used by "full-match" logic</param>
        /// <param name="ignoreOnEmptyParameters">Block will not be counted in intersection calculations if has empty FullMatch and Contains words</param>
        /// <returns></returns>
        public SBlock BlockOr(IEnumerable<string> containsWords, IEnumerable<string> fullMatchWords, bool ignoreOnEmptyParameters = false)
        {

            //SBlock sb = new BlockOr()
            //{
            //    _tsm = this,
            //    InternalBlockOperation = SBlock.eOperation.OR,
            //    BlockId = this.cntBlockId++,
            //    IsLogicalBlock = false
            //};

            SBlock sb = new BlockOr()
            {
                _tsm = this,
                InternalBlockOperation = SBlock.eOperation.OR,
                BlockId = this.cntBlockId++,
                IsLogicalBlock = false
            };

            Blocks.Add(sb.BlockId, sb);

            this.WordsPrepare(fullMatchWords, true, ref sb.ParsedWords);
            this.WordsPrepare(containsWords, false, ref sb.ParsedWords);

            if (ignoreOnEmptyParameters && sb.ParsedWords.Count == 0)
                sb.Ignored = true;

            toComputeWordsOrigin = true;
            return sb;
        }


        /// <summary>
        /// 
        /// </summary>
        /// <param name="searchKeywords"></param>
        /// <param name="fullMatch"></param>
        /// <param name="wordsList"></param>
        internal void WordsPrepare(IEnumerable<string> searchKeywords, bool fullMatch, ref Dictionary<string,bool> wordsList)
        {
            string word = "";
            
            if (searchKeywords == null)
                return;

            foreach (var wrd in searchKeywords)
            {
                if (wrd == null)
                    continue;

                word = wrd.ToLower();

                if (word.Trim().Length < 3 || word.Contains(" "))
                    continue;

                
                //this.PureWords.Add(word, new TextSearchTable.PureWordDef() { FullMatch = fullMatch, Processed = false });
                ////Adding also words to blocks
                //wordsList.Add(word, fullMatch);

                if (!this.PureWords.ContainsKey(word))
                {
                    this.PureWords.Add(word, new TextSearchTable.PureWordDef() { FullMatch = fullMatch, Processed = false });
                }
                else
                {
                    //In case if word already in the list and is fullMatch, but supplied in not fullmatch we change to contains
                    if (!fullMatch && this.PureWords[word].FullMatch)
                    {
                        this.PureWords[word].FullMatch = fullMatch;
                        this.PureWords[word].Processed = false;
                    }
                }

                //Adding also words to blocks
                if (!wordsList.ContainsKey(word))
                    wordsList.Add(word, fullMatch);
                else
                {
                    //In case if word already in the list and is fullMatch, but supplied in not fullmatch we change to contains
                    if (!fullMatch && wordsList[word])
                        wordsList[word] = fullMatch;
                }
            }
        }
        

    }
}
