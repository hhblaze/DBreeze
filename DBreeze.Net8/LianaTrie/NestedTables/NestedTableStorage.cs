/* 
  Copyright (C) 2012 dbreeze.tiesky.com / Alex Solovyov / Ivars Sudmalis.
  It's free software for those who think that it should be free.
*/

using System;
using System.Runtime.CompilerServices;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using DBreeze.Storage;

namespace DBreeze.LianaTrie
{
    internal class NestedTableStorage :IStorage
    {
        // The nested table reader expects five-byte links at every depth.
        internal const ushort PointerLength = 5;
        internal DBreeze.DataTypes.NestedTableInternal Owner;
        readonly IStorage _masterStorage;
        internal IStorage MasterStorage => _masterStorage;
        TrieSettings _trieSettings = null;

        public NestedTableStorage(IStorage masterStorage, TrieSettings trieSettings)
        {
            _masterStorage = masterStorage;
            _trieSettings = trieSettings;
            _trieSettings.POINTER_LENGTH = PointerLength;
        }

        public TrieSettings TrieSettings
        {
            get { 
                //Returning trie settigns of the nested table, together with the new root start
                return this._trieSettings; 
            }
        }

        public DBreezeConfiguration DbreezeConfiguration
        {
            get { return this._masterStorage.DbreezeConfiguration; }
        }

        public string Table_FileName
        {
            get { return _masterStorage.Table_FileName; }
        }

        internal static void CheckRootWidth(ReadOnlySpan<byte> root, int masterWidth)
        {
            // A legacy mixed root stored a master-width pointer before its count,
            // even though the child nodes used five-byte fields.
            ReadOnlySpan<byte> signature = "dbreeze.tiesky.com"u8;
            int start = 2 + masterWidth + sizeof(ulong);
            if (masterWidth != PointerLength && root.Length >= start + signature.Length &&
                root[0] == 1 && root[1] == 1 && root.Slice(start, signature.Length).SequenceEqual(signature))
                throw new System.IO.InvalidDataException("Nested table root and node pointer widths disagree.");
        }

        public byte[] Table_WriteToTheEnd(byte[] data)
        {
            byte[] pointer = _masterStorage.Table_WriteToTheEnd(data);
            return pointer is { Length: PointerLength } ? pointer : AlignPointer(pointer);
        }

        private static byte[] AlignPointer(byte[] pointer)
        {
            if (pointer == null || pointer.Length < 1 || pointer.Length > sizeof(long))
                throw new InvalidOperationException("Invalid storage pointer length.");

            ReadOnlySpan<byte> address = pointer.AsSpan().TrimStart((byte)0);
            if (address.Length > PointerLength)
                throw new InvalidOperationException("Storage position does not fit the nested table pointer length.");
            byte[] result = new byte[PointerLength];
            address.CopyTo(result.AsSpan(PointerLength - address.Length));
            return result;
        }

        public void Table_WriteByOffset(long offset, byte[] data)
        {
            this._masterStorage.Table_WriteByOffset(offset, data);
            
        }

        public void Table_WriteByOffset(byte[] offset, byte[] data)
        {
            this._masterStorage.Table_WriteByOffset(offset, data);           
        }

        public byte[] Table_Read(bool useCache, long offset, int quantity)
        {
            return this._masterStorage.Table_Read(useCache, offset, quantity);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal CommittedRecordRead BeginRecordRead(bool point, int countHint)
        {
            // Historically a nested table delegates to Table_Read, including
            // point selections. Preserve its buffered/read-ahead route instead
            // of promoting it to the master's direct-key mmap fast path.
            return _masterStorage.BeginRecordRead(true, point: false, countHint);
        }

        internal byte[] ReadCommittedProbe(long offset, int count, out long epoch) =>
            _masterStorage.ReadRecordProbe(true, offset, count, out epoch);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal byte[] ExpandCommittedRecord(long record, byte[] data, long epoch, ref ValueRecordHeader header) =>
            _masterStorage.ExpandCommittedRecord(record, data, epoch, point: false, ref header);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal byte[] ReadCommittedPayload(long record, long epoch, ref ValueRecordHeader header, out byte[] refreshedKey) =>
            _masterStorage.ReadCommittedPayload(record, epoch, point: false, ref header, out refreshedKey);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal byte[] ReadCommittedValue(LTrieRow row, bool full, uint start, uint length) =>
            _masterStorage.ReadCommittedValue(row, point: false, full, start, length);

        public byte[] Table_Read(bool useCache, byte[] offset, int quantity)
        {
            return this._masterStorage.Table_Read(useCache, offset, quantity);
        }

        public void Table_Dispose()
        {
           //DO NOTHING
        }


        public void Commit()
        {            
            this._masterStorage.Commit();
        }

        public void Rollback()
        {
            this._masterStorage.Rollback();
        }

        public void TransactionalCommit()
        {
            this._masterStorage.TransactionalCommit();
        }

        public void TransactionalCommitIsFinished()
        {
            this._masterStorage.TransactionalCommitIsFinished();
        }

        public void TransactionalRollback()
        {
            this._masterStorage.TransactionalRollback();
        }

        public void RecreateFiles()
        {
            //DO NOTHING
        }

        /// <summary>
        /// Works only for master tables
        /// </summary>
        /// <param name="newTableFullPath"></param>
        public void RestoreTableFromTheOtherTable(string newTableFullPath)
        {
            //DO NOTHING
        }


        public DateTime StorageFixTime
        {
            get { return this._masterStorage.StorageFixTime; }
        }


        public long Length
        {
            get { return this._masterStorage.Length; }
        }
    }
}
