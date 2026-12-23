/* 
  Copyright (C) 2012 dbreeze.tiesky.com / Alex Solovyov / Ivars Sudmalis.
  It's free software for those who think that it should be free.
*/
using System;
using System.Runtime.CompilerServices;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using DBreeze.Utils;

namespace DBreeze.Storage
{
    /// <summary>
    /// Storage layer
    /// </summary>
    public class StorageLayer : IStorage
    {
      
        IStorage _tableStorage = null;        
        
        internal bool CommitOutcomeUnknown => _tableStorage is RISR { CommitOutcomeUnknown: true };
        // Preserve interface dispatch for custom storage layers.
        internal MSR MemoryForAppend => GetType() == typeof(StorageLayer) ? _tableStorage as MSR : null;
        // A trie can transfer freshly serialized buffers directly to the backend.
        internal IStorage StorageForSerializedWrites => _tableStorage;
        internal bool IsMemory => _tableStorage is MSR;
        internal bool IsLocalDisk => _tableStorage is FSR;
        internal void RestoreFromDisk(FSR.RestoreFiles files) => ((FSR)_tableStorage).RestoreFromDisk(files);
        internal void ValidateOpenRestoreSource() => ((FSR)_tableStorage).ValidateOpenSource();
        internal bool IsLocal => _tableStorage is FSR or MSR;

        public StorageLayer(string fileName, TrieSettings trieSettings, DBreezeConfiguration configuration)
            : this(fileName, trieSettings, configuration, null, false, false, FileMode.OpenOrCreate) { }

        internal StorageLayer(string fileName, TrieSettings trieSettings, DBreezeEngine owner,
            bool restoreSource = false, bool userTable = false, FileMode mode = FileMode.OpenOrCreate)
            : this(fileName, trieSettings, owner.Configuration, owner, restoreSource, userTable, mode) { }

        private StorageLayer(string fileName, TrieSettings trieSettings, DBreezeConfiguration configuration,
            DBreezeEngine owner, bool restoreSource, bool userTable, FileMode mode)
        {
            if (trieSettings == null)
                throw new ArgumentNullException("trieSettings");
            if (configuration == null)
                throw new ArgumentNullException("configuration");
            if (trieSettings.POINTER_LENGTH < 1 || trieSettings.POINTER_LENGTH > 8)
                throw new ArgumentOutOfRangeException("trieSettings.POINTER_LENGTH", "POINTER_LENGTH must be between 1 and 8 bytes.");

            // The offline placement helper uses the public StorageLayer
            // constructor without an engine. It may still reject the operation.
            var cleanup = owner == null ? FSR.RollbackCleanup.Standalone
                : userTable && owner.HasRegisteredPlacement ? FSR.RollbackCleanup.PreserveIdentity
                : FSR.RollbackCleanup.Recreate;

            if (trieSettings.StorageWasOverriden)
            {
                switch (trieSettings.AlternativeTableStorageType)
                {
                    case DBreezeConfiguration.eStorage.DISK:

                        _tableStorage = new FSR(fileName, trieSettings, configuration, restoreSource, userTable, mode,
                            cleanup);

                        break;
                    case DBreezeConfiguration.eStorage.MEMORY:

                        _tableStorage = (IStorage)new MSR(fileName, trieSettings, configuration);

                        break;
                    case DBreezeConfiguration.eStorage.RemoteInstance:

                        _tableStorage = new RISR(fileName, trieSettings, configuration,
                            owner == null ? configuration.RICommunicator : owner.RemoteTransport, stopOnUnconfirmedCommit: true);

                        break;
                    default:
                        throw new ArgumentOutOfRangeException("trieSettings.AlternativeTableStorageType");
                }
            }
            else
            {
                switch (configuration.Storage)
                {
                    case DBreezeConfiguration.eStorage.DISK:

                        _tableStorage = new FSR(fileName, trieSettings, configuration, restoreSource, userTable, mode,
                            cleanup);

                        break;
                    case DBreezeConfiguration.eStorage.MEMORY:

                        _tableStorage = (IStorage)new MSR(fileName, trieSettings, configuration);

                        break;
                    case DBreezeConfiguration.eStorage.RemoteInstance:

                        _tableStorage = new RISR(fileName, trieSettings, configuration,
                            owner == null ? configuration.RICommunicator : owner.RemoteTransport, stopOnUnconfirmedCommit: true);

                        break;
                    default:
                        throw new ArgumentOutOfRangeException("configuration.Storage");
                }
            }

        }

        public TrieSettings TrieSettings
        {
            get { return _tableStorage.TrieSettings; }
        }

        public DBreezeConfiguration DbreezeConfiguration
        {
            get { return _tableStorage.DbreezeConfiguration; }
        }

        public string Table_FileName
        {
            get { return _tableStorage.Table_FileName; }
        }

        public void Table_Dispose()
        {
            _tableStorage.Table_Dispose();
        }

        public void Commit()
        {
            _tableStorage.Commit();
        }

        /// <summary>
        /// Restores overwritten bytes and ends the current preparation.
        /// Previously appended bytes can remain in the physical address space.
        /// </summary>
        public void Rollback()
        {
            _tableStorage.Rollback();
        }

        public void TransactionalCommit()
        {
            _tableStorage.TransactionalCommit();
        }

        public void TransactionalCommitIsFinished()
        {
            _tableStorage.TransactionalCommitIsFinished();
        }

        /// <inheritdoc cref="Rollback"/>
        public void TransactionalRollback()
        {
            _tableStorage.TransactionalRollback();
        }

        public void RecreateFiles()
        {
            _tableStorage.RecreateFiles();
        }

        /// <summary>
        /// Writes the supplied bytes at the given offset. The caller can reuse
        /// the array after this call returns, including before commit.
        /// </summary>
        public void Table_WriteByOffset(long offset, byte[] data)
        {
            switch (_tableStorage)
            {
                case FSR disk:
                    disk.WriteByOffset(offset, data, copyInput: true);
                    break;
                case MSR memory:
                    memory.WriteByOffset(offset, data, copyInput: true);
                    break;
                case RISR remote:
                    remote.WriteByOffset(offset, data, copyInput: true);
                    break;
                default:
                    throw new InvalidOperationException("Unsupported table storage.");
            }
        }

        /// <inheritdoc cref="Table_WriteByOffset(long, byte[])"/>
        public void Table_WriteByOffset(byte[] offset, byte[] data)
        {
            Table_WriteByOffset((long)offset.DynamicLength_To_UInt64_BigEndian(), data);
        }

        /// <summary>
        /// Appends the supplied bytes. The caller can reuse the array after
        /// this call returns, including before commit.
        /// </summary>

        public byte[] Table_WriteToTheEnd(byte[] data)
        {
            return _tableStorage.Table_WriteToTheEnd(data);
        }

        public byte[] Table_Read(bool useCache, long offset, int quantity)
        {
            return _tableStorage.Table_Read(useCache, offset, quantity);
        }

        public byte[] Table_Read(bool useCache, byte[] offset, int quantity)
        {
            return _tableStorage.Table_Read(useCache, offset, quantity);
        }

        internal byte[] Table_ReadRecordContinuation(bool useCache, long recordOffset, long offset, int quantity)
        {
            if (useCache && _tableStorage is FSR fsr)
                return fsr.Table_ReadRecordContinuation(true, recordOffset, offset, quantity);
            return _tableStorage.Table_Read(useCache, offset, quantity);
        }

        internal bool TryTableReadCommittedInto(long offset, scoped Span<byte> destination, out long epoch, bool point = true)
        {
            epoch = 0;
            if (_tableStorage is FSR fsr)
                return fsr.TryTableReadCommittedInto(offset, destination, out epoch, point);
            return _tableStorage is MSR memory &&
                memory.TryTableReadCommittedInto(offset, destination, out epoch);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal byte[] ReadCommittedProbe(long offset, int count, out long epoch)
        {
            if (_tableStorage is FSR disk)
                return disk.ReadCommittedProbe(offset, count, out epoch);
            if (_tableStorage is MSR memory)
                return memory.ReadCommittedProbe(offset, count, out epoch);
            return ReadOtherCommittedProbe(offset, count, out epoch);
        }

        private byte[] ReadOtherCommittedProbe(long offset, int count, out long epoch)
        {
            using var reader = new CommittedRecordRead(_tableStorage, true);
            epoch = reader.Epoch;
            return reader.Read(offset, count);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal byte[] ReadCommittedPointProbe(long offset, int count, out long epoch)
        {
            if (_tableStorage is FSR disk)
                return disk.ReadCommittedProbe(offset, count, out epoch, point: true);
            return ReadCommittedProbe(offset, count, out epoch);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal byte[] ExpandCommittedRecord(long record, byte[] data, long epoch,
            bool point, ref ValueRecordHeader header)
        {
            if (_tableStorage is FSR disk)
                return disk.ExpandCommittedRecord(record, data, epoch, point, ref header);
            if (_tableStorage is MSR memory)
                return memory.ExpandCommittedRecord(record, data, epoch, ref header);
            return CommittedValueRead.ExpandFallback(_tableStorage, record, data, epoch, ref header);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal byte[] ReadCommittedPayload(long record, long epoch, bool point,
            ref ValueRecordHeader header, out byte[] refreshedKey)
        {
            if (_tableStorage is FSR disk)
                return disk.ReadCommittedPayload(record, epoch, point, ref header, out refreshedKey);
            if (_tableStorage is MSR memory)
                return memory.ReadCommittedPayload(record, epoch, ref header, out refreshedKey);
            return CommittedValueRead.PayloadFallback(_tableStorage, record, epoch, ref header, out refreshedKey);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal byte[] ReadCommittedValue(DBreeze.LianaTrie.LTrieRow row, bool point, bool full, uint start, uint length)
        {
            if (_tableStorage is FSR disk)
                return disk.ReadCommittedValue(row, point, full, start, length);
            if (_tableStorage is MSR memory)
                return memory.ReadCommittedValue(row, full, start, length);
            return CommittedValueRead.Fallback(_tableStorage, row, full, start, length);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal CommittedRecordRead BeginRecordRead(bool point, int countHint)
        {
            if (_tableStorage is FSR disk)
                return new CommittedRecordRead(disk, point, countHint);
            if (_tableStorage is MSR memory)
                return new CommittedRecordRead(memory);
            return new CommittedRecordRead(_tableStorage, true);
        }

        internal byte[] TableReadCommittedPoint(long offset, int quantity)
        {
            if (_tableStorage is FSR fsr)
                return fsr.TableReadCommittedPoint(offset, quantity);
            return _tableStorage.Table_Read(true, offset, quantity);
        }
        public void RestoreTableFromTheOtherTable(string newTableFullPath)
        {
            _tableStorage.RestoreTableFromTheOtherTable(newTableFullPath);
        }


        public DateTime StorageFixTime
        {
            get { return _tableStorage.StorageFixTime; }
        }


        public long Length
        {
            get { return _tableStorage.Length; }
        }
    }
}
