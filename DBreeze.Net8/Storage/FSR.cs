/*
  Copyright (C) 2012 dbreeze.tiesky.com / Alex Solovyov / Ivars Sudmalis.
  It's a free software for those, who think that it should be free.
*/

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading;
//using Microsoft.Win32.SafeHandles;

using DBreeze.Utils;
using DBreeze.Exceptions;

namespace DBreeze.Storage
{
    /// <summary>
    /// DBreeze random and sequential disk IO buffers implementation.
    /// Specially designed for DBreeze specific storage format.
    /// Not for common usage.
    /// </summary>
    internal partial class FSR : IStorage
    {
        //!!try catches can be taken away from reads and writes, when procs are fully balanced

        #region "Variables"

        /// <summary>
        /// Indicates subsystem vitality
        /// </summary>
        public bool IsOperable = true;
        /// <summary>
        /// Random buffer
        /// </summary>
        readonly BufferedWriteSet _randBuf = new BufferedWriteSet();

        readonly RollbackIndex _rollbackCache = new();

        /// <summary>
        /// Random buffer maximal size before flush
        /// </summary>
        int maxRandomBufferSize = 3000000; //Random buffer size before flush
        int maxRandomElementsCount = 500; //Random buffer maximal quantity of elements in buffer before flush

        readonly bool _countPendingSegments;
        int _seqBufCapacity = 1048576;
        MemoryStorage _seqBuf = new MemoryStorage(1024, 1024 * 100, MemoryStorage.eMemoryExpandStartegy.FIXED_LENGTH_INCREASE);

        int usedBufferSize = 0; //Used buffer size before flush
        /// <summary>
        /// Rollback file re-creation after initialization
        /// </summary>
        public int MaxRollbackFileSize = 131072;

        string _fileName = String.Empty;
        readonly bool _isTransactionJournal;
        ulong ulFileName = 0;   //ulong file name, for backup purposes
        readonly ReaderWriterLockSlim lock_fs = new ReaderWriterLockSlim(LockRecursionPolicy.NoRecursion);
        FileStream _fsData = null;
        FileStream _fsRollback = null;
        FileStream _fsRollbackHelper = null;
        const int SharedReadBufferSize = 8 * 1024;
        const int SingleReaderReadAheadSize = 4 * 1024;
        const int ReadPageSize = 32 * 1024;
        const int ContendedReadWindowSize = 512;
        const int SmallReadThreshold = 256;
        readonly object _sharedReadLane = new object();
        byte[] _sharedReadBuffer;
        long _sharedReadBufferOffset;
        int _sharedReadBufferLength;
        long _sharedReadBufferMutationVersion;
        bool _sharedReadBufferIsBackward;
        readonly bool _allowScanMapping;
        bool _lastJumpBackwards;
        int _scatterScore;
        static long _nextInstanceId;
        readonly long _instanceId = Interlocked.Increment(ref _nextInstanceId);
        long _mutationVersion = 1;
        // Unlike the page-cache mutation version, this changes when rollback
        // overlays are retired, even if no additional data-file write occurs.
        // All accesses hold existing storage admission (or run before publication).
        internal long CommittedReadEpoch = 1;
        long _physicalDataLength;
        readonly CommittedMappedReadBudgetRegistry.Budget _mappedReadBudget;
        MemoryMappedFile _committedMappedFile;
        MemoryMappedViewAccessor _committedMappedView;
        long _committedMappedLength;
        long _committedMappedReservation;
        long _committedMappingAttemptVersion = -1;
        bool _committedMappingDisabledForTesting;
        bool _waitingForViewBudget;
        const int LargeViewWarmupProbes = 256;
        int _largeReadWarmup;

        [ThreadStatic]
        static ReadPageCache _threadReadPageCache;
        [ThreadStatic]
        static ReadPageCache _threadContendedReadWindow;

        sealed class ReadPageCache
        {
            public byte[] Buffer;
            public long OwnerId;
            public long MutationVersion;
            public long PageOffset;
            public int PageLength;
            public byte CandidateAccessCount;
            public bool IsPopulated;
            public bool IsBackward;
        }

        /// <summary>
        /// Pointer to the end of file, before current commit
        /// </summary>
        long eofData = 0;
        long eofRollback = 0;

        TrieSettings _trieSettings = null;
        ushort DefaultPointerLen = 0;
        DBreezeConfiguration _configuration = null;

        bool _backupIsActive = false;

        /// <summary>
        /// DateTime when file was initialized. Is remembered by LTrieRow, based on this file.
        /// If file is change after RestoreTableFromTheOtherTable or RecreateFiles,
        /// LTrieRow will have different version and will return exception.
        /// </summary>
        // LTrieRow uses this generation stamp to reject stale links after a table
        // restore/recreate. It is read on every point lookup, so it must not acquire
        // the storage I/O lock. InitFiles publishes the new generation atomically.
        long _storageFixTimeTicks = DateTime.UtcNow.Ticks;

        #endregion

        private readonly struct StorageLockScope : IDisposable
        {
            private readonly ReaderWriterLockSlim _lock;
            private readonly object _writeGate;
            private readonly bool _write;

            public StorageLockScope(ReaderWriterLockSlim sync, object writeGate, bool write)
            {
                _lock = sync;
                _writeGate = writeGate;
                _write = write;
                if (write)
                {
                    Monitor.Enter(writeGate);
                    try
                    {
                        sync.EnterWriteLock();
                    }
                    catch
                    {
                        Monitor.Exit(writeGate);
                        throw;
                    }
                }
                else
                    sync.EnterReadLock();
            }

            public void Dispose()
            {
                if (_lock == null)
                    return;

                if (_write)
                {
                    _lock.ExitWriteLock();
                    Monitor.Exit(_writeGate);
                }
                else
                    _lock.ExitReadLock();
            }
        }

        private StorageLockScope AcquireReadLock() => new StorageLockScope(lock_fs, null, false);
        // Only a short mapped copy may hold one of these gates. A writer
        // withdraws the published array and drains readers before touching
        // storage. No user callbacks, trie traversal or storage lock acquisition
        // may happen under a gate.
        private object[] _pointGates;
        private object[] _publishedPointGates;

        private void PublishPointGates()
        {
            if (_pointGates == null)
            {
                var gates = new object[16];
                for (int i = 0; i < gates.Length; i++)
                    gates[i] = new object();
                _pointGates = gates;
            }
            Volatile.Write(ref _publishedPointGates, _pointGates);
        }

        private void DrainPointGates()
        {
            var gates = Interlocked.Exchange(ref _publishedPointGates, null);
            if (gates == null) return;
            try
            {
                foreach (object gate in gates)
                    lock (gate) { }
            }
            catch
            {
                // A failed admission (e.g. Thread.Interrupt) has not changed
                // storage. The next writer must still drain the same readers.
                Volatile.Write(ref _publishedPointGates, gates);
                throw;
            }
        }

        private bool TryPointCopy(long offset, scoped Span<byte> destination, out long epoch)
        {
            epoch = 0;
            var gates = Volatile.Read(ref _publishedPointGates);
            if (gates == null) return false;
            lock (gates[Environment.CurrentManagedThreadId & (gates.Length - 1)])
            {
                if (gates != Volatile.Read(ref _publishedPointGates) ||
                    offset < 0 || offset > _committedMappedLength - destination.Length ||
                    offset > eofData - destination.Length || TransactionalCommitIsStarted || _rollbackCache.Count != 0)
                    return false;
                ReadCommittedMappedCore(offset, destination);
                epoch = CommittedReadEpoch;
                return true;
            }
        }

        private bool TryPointValue(DBreeze.LianaTrie.LTrieRow row, out byte[] value)
        {
            value = null;
            var gates = Volatile.Read(ref _publishedPointGates);
            if (gates == null || row.ValueFullLength > 4096) return false;
            lock (gates[Environment.CurrentManagedThreadId & (gates.Length - 1)])
            {
                if (gates != Volatile.Read(ref _publishedPointGates) ||
                    TransactionalCommitIsStarted || _rollbackCache.Count != 0 ||
                    CommittedValueRead.NeedsRefresh(row, CommittedReadEpoch))
                    return false;
                row.EnsureStorageIncarnation(StorageFixTime);
                if (!CommittedValueRead.Range(row, true, 0, 0, out long offset, out int count, out value))
                    return true;
                if (offset < 0 || offset > _committedMappedLength - count || offset > eofData - count)
                    return false;
                value = GC.AllocateUninitializedArray<byte>(count);
                ReadCommittedMappedCore(offset, value);
                return true;
            }
        }

        private StorageLockScope AcquireWriteLock(bool mapping = false)
        {
            DurabilityTestHooks.Hit("storage.write-admission");
            var scope = new StorageLockScope(lock_fs, _sharedReadLane, true);
            if (!mapping && Volatile.Read(ref _publishedPointGates) != null)
            {
                try { DrainPointGates(); }
                catch { scope.Dispose(); throw; }
            }
            return scope;
        }

        internal enum RollbackCleanup { Recreate, PreserveIdentity, Standalone }

        internal abstract class SystemFileSettings : TrieSettings
        {
            internal ReadOnlyMemory<byte> ExpectedIds;
        }

        // Reading the recovered schema is necessary to verify the placement.
        // Recycling an inactive log can wait until that decision is made.
        internal sealed class SchemaSettings : SystemFileSettings
        {
            internal FSR PendingCleanup;

            internal void CompleteOpen(bool registered)
            {
                var storage = PendingCleanup;
                PendingCleanup = null;
                storage?.RecycleRollbackFile(registered);
            }
        }

        public FSR(string fileName, TrieSettings trieSettings, DBreezeConfiguration configuration)
            : this(fileName, trieSettings, configuration, false) { }

        internal FSR(string fileName, TrieSettings trieSettings, DBreezeConfiguration configuration, bool restoreSource, bool userTable = false, FileMode mode = FileMode.OpenOrCreate, RollbackCleanup cleanup = RollbackCleanup.Recreate)
        {
            this._fileName = fileName;
            _isTransactionJournal = Path.GetFileName(fileName)
                .StartsWith("_DBreezeTranJrnl", StringComparison.Ordinal);
            this._configuration = configuration;
            _mappedReadBudget = CommittedMappedReadBudgetRegistry.Get(configuration);
            this._trieSettings = trieSettings;
            DefaultPointerLen = this._trieSettings.POINTER_LENGTH;

            _backupIsActive = this._configuration.Backup.IsActive;
            _countPendingSegments = userTable && !_backupIsActive;
            _allowScanMapping = userTable && Environment.Is64BitProcess;

            // Only backup records identify a file by its numeric id.
            if (_backupIsActive)
                ulFileName = configuration.Backup.BackupFNP.ParseFilename(Path.GetFileNameWithoutExtension(fileName));

            FileStream data = null;
            if (restoreSource)
                data = OpenValidatedSource(fileName, trieSettings);
            else if (trieSettings.RollbackRecovery == RollbackRecoveryIntent.FinalizeJournalCommitted)
                data = OpenCommittedData(fileName, trieSettings);
            InitFiles(data, mode, cleanup);
        }

        // Check one file at a time. A journal can include the same table in
        // several decisions, and must not require one live handle per name.
        internal static bool HasCommittedData(string path, TrieSettings settings, bool requireFiles)
        {
            try
            {
                using var data = OpenCommittedData(path, settings);
                if (requireFiles)
                {
                    // Preflight every participant before clearing the first marker.
                    using var rollback = OpenFile(path + ".rol", FileMode.Open);
                    using var helper = OpenFile(path + ".rhp", FileMode.Open);
                    if (OperatingSystem.IsWindows())
                    {
                        // Reject a shared participant before finalizing any table.
                        IndependentWindowsLength(data.SafeFileHandle, path);
                        IndependentWindowsLength(rollback.SafeFileHandle, rollback.Name);
                        IndependentWindowsLength(helper.SafeFileHandle, helper.Name);
                    }
                }
                return true;
            }
            catch (FileNotFoundException) when (!requireFiles)
            {
                // Older journals can include the source of a completed transfer.
                // Only a completely absent file set is compatible with that case.
                using var rollback = OpenCompanion(path + ".rol");
                using var helper = OpenCompanion(path + ".rhp");
                if (rollback != null || helper != null)
                    throw;
                return false;
            }
        }

        // Check again under the handle that InitFiles will use. A file removed
        // or shortened since the first pass must not become a fresh empty table.
        private static FileStream OpenCommittedData(string path, TrieSettings settings)
        {
            var data = OpenFile(path, FileMode.Open);
            try
            {
                if (GetLength(data) < settings.ROOT_SIZE)
                    throw new InvalidDataException($"Committed table '{path}' has an incomplete root.");
                return data;
            }
            catch
            {
                data.Dispose();
                throw;
            }
        }

        // Hold the same exclusive handle from validation through initialization. A missing
        // or empty donor must never reach normal table creation or rollback processing.
        private static FileStream OpenRestoreDataFile(string fileName)
        {
            FileStream data;
            try
            {
                data = OpenFile(fileName, FileMode.Open);
            }
            catch (DirectoryNotFoundException ex)
            {
                throw new FileNotFoundException("The source table directory does not exist.", fileName, ex);
            }

            try
            {
                if (GetLength(data) == 0)
                    throw new FileNotFoundException("The source table file is empty.", fileName);
                return data;
            }
            catch
            {
                data.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Physical length of the storage file
        /// </summary>
        public long Length
        {
            get { using (AcquireReadLock()) { return this.eofData; } }
        }

        /// <summary>
        /// Returns time of file initiation, ead remarks on
        /// </summary>
        public DateTime StorageFixTime
        {
            get { return new DateTime(Volatile.Read(ref _storageFixTimeTicks), DateTimeKind.Utc); }
        }

        /// <summary>
        ///
        /// </summary>
        public TrieSettings TrieSettings
        {
            get { return _trieSettings; }
        }

        /// <summary>
        ///
        /// </summary>
        public DBreezeConfiguration DbreezeConfiguration
        {
            get { return this._configuration; }
        }

        /// <summary>
        ///
        /// </summary>
        public string Table_FileName
        {
            get { return this._fileName; }
        }

        /// <summary>
        ///
        /// </summary>
        public void Table_Dispose()
        {
            using (AcquireWriteLock())
            {
                if (_fsData != null)
                {
                    DisposeCommittedMappedView();
                    _fsData.Dispose();
                    _fsData = null;
                }

                if (_fsRollback != null)
                {
                    _fsRollback.Dispose();
                    _fsRollback = null;
                }

                if (_fsRollbackHelper != null)
                {
                    _fsRollbackHelper.Dispose();
                    _fsRollbackHelper = null;
                }

                _seqBuf.Dispose();
                _randBuf.Clear();
                unchecked { CommittedReadEpoch++; }
                _rollbackCache.Clear();
                usedBufferSize = 0;
                eofData = 0;
                eofRollback = 0;
                _physicalDataLength = 0;
                InvalidateReadCache();
                _sharedReadBuffer = null;
                TransactionalCommitIsStarted = false;
            }

        }

        #region Initialization

        private void InitFiles(FileStream existingData = null, FileMode mode = FileMode.OpenOrCreate, RollbackCleanup cleanup = RollbackCleanup.Recreate)
        {
            //Creates filestreams and rollbacks, restores rollback to the initial file, if necessary

            try
            {
                // The existence test in Scheme cannot guarantee that a file
                // is still absent here. Never adopt an existing file for a new name.
                _fsData = existingData ?? OpenFile(_fileName, mode);
                _fsRollback = OpenFile(_fileName + ".rol", mode);
                _fsRollbackHelper = OpenFile(_fileName + ".rhp", mode);
                if (_trieSettings is PinnedSettings pin)
                    CheckOpenedFiles(pin, replaced: mode == FileMode.CreateNew);
                else if (_trieSettings is SystemFileSettings system && !system.ExpectedIds.IsEmpty)
                    CheckOpenedSystemFiles(system.ExpectedIds.Span);
                // First use of a registered queue or resource table still emits
                // only the initial root. The reset event belongs to new user tables.
                if (mode == FileMode.CreateNew && _backupIsActive && !_trieSettings.InternalTable)
                    _configuration.Backup.WriteBackupElement(ulFileName, 5, 0, null);

                // A hard link can appear after registration without changing the file ID.
                // Closed-set capture only reads its source and may allow shared names.
                bool independent = mode == FileMode.Open && cleanup != RollbackCleanup.Standalone &&
                    OperatingSystem.IsWindows();
                _physicalDataLength = independent
                    ? IndependentWindowsLength(_fsData.SafeFileHandle, _fileName)
                    : GetLength(_fsData);
                // OpenRegistered must not turn a missing or incomplete
                // table into a new one. Validate the handle we actually opened.
                if (mode == FileMode.Open && _physicalDataLength < _trieSettings.ROOT_SIZE)
                    throw new InvalidDataException($"Incomplete DBreeze table '{_fileName}'.");

                //!!!!We dont have this value in root yet, could have and economize tail of the file in case if rollback occured

                if (_physicalDataLength == 0)
                {
                    //Writing initial root data

                    byte[] root = new byte[this._trieSettings.ROOT_SIZE];
                    WriteDataAt(root, 0, root.Length, 0);


                    if (_backupIsActive)
                    {
                        this._configuration.Backup.WriteBackupElement(ulFileName, 0, 0, new byte[this._trieSettings.ROOT_SIZE]);
                    }

                    //no flush here
                }

                long markerLength = independent
                    ? IndependentWindowsLength(_fsRollbackHelper.SafeFileHandle, _fsRollbackHelper.Name)
                    : GetLength(_fsRollbackHelper);
                // Even an inactive rollback file will be reused on the next write.
                long rollbackLength = independent
                    ? IndependentWindowsLength(_fsRollback.SafeFileHandle, _fsRollback.Name)
                    : 0;
                if (markerLength != 0)
                {
                    InitRollback(markerLength, mode);
                    if ((independent ? rollbackLength : GetLength(_fsRollback)) >= MaxRollbackFileSize)
                        ScheduleRollbackCleanup(cleanup);
                }

                // Startup recovery can extend the data file beyond the initial root.
                eofData = _physicalDataLength;
                Volatile.Write(ref _storageFixTimeTicks, DateTime.UtcNow.Ticks);
                InvalidateCommittedMappedView();
            }
            catch (Exception ex)
            {
                IsOperable = false;
                try { CloseStorageStreams(); }
                catch { }
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.DB_IS_NOT_OPERABLE, "FSR INIT FAILED: " + this._fileName, ex);
            }

        }




        #endregion

        #region InitRollback

        private struct StartupRollbackRecord
        {
            public long DataOffset;
            public long RollbackOffset;
            public long Length;
        }

        private void InitRollback(long length, FileMode mode)
        {
            // The durable journal has already decided this participant. Its
            // rollback length is no longer needed, even if the marker is torn.
            if (_trieSettings.RollbackRecovery == RollbackRecoveryIntent.FinalizeJournalCommitted)
            {
                ClearRollbackMarker(true);
                return;
            }

            // In an explicitly opened existing set, a prefix cannot tell us
            // whether the low bytes held zero or a pending rollback length.
            Span<byte> marker = stackalloc byte[sizeof(long)];
            if (length < marker.Length)
            {
                if (mode == FileMode.Open)
                    throw new InvalidDataException($"Incomplete DBreeze rollback marker: '{_fileName}.rhp'.");
                // Ordinary opens historically zero-extend a short marker.
                marker.Clear();
            }
            ReadExactlyAt(_fsRollbackHelper, marker[..(int)Math.Min(length, marker.Length)], 0);
            eofRollback = BinaryPrimitives.ReadInt64BigEndian(marker) ^ long.MinValue;

            if (eofRollback != 0)
            {
                RestoreInitRollback(mode == FileMode.Open);
                ClearRollbackMarker(false);
            }
        }

        private void ClearRollbackMarker(bool synchronizeBackup)
        {
            eofRollback = 0;
            byte[] marker = eofRollback.To_8_bytes_array_BigEndian();
            WriteAt(_fsRollbackHelper, marker, 0, marker.Length, 0);
            DurabilityTestHooks.Hit("storage.zero-marker.written");
            FlushFile(_fsRollbackHelper);
            DurabilityTestHooks.Hit("storage.zero-marker.flushed");
            DurabilityTestHooks.Hit("recovery.marker.flushed");

            if (synchronizeBackup && _backupIsActive)
            {
                _configuration.Backup.WriteBackupElement(ulFileName, 2, 0, marker);
                _configuration.Backup.Flush();
            }
        }

        private void ScheduleRollbackCleanup(RollbackCleanup cleanup)
        {
            if (_trieSettings is SchemaSettings schema)
            {
                schema.PendingCleanup = this;
                return;
            }

            // Registration checks these two reserved system tables offline.
            // Their next engine open owns any optional log cleanup.
            if (cleanup == RollbackCleanup.Standalone &&
                Path.GetFileName(_fileName) is Scheme.SchemaFileName or "_DBreezeTranJrnl")
                return;

            RecycleRollbackFile(cleanup == RollbackCleanup.PreserveIdentity || _trieSettings is RetainedSystemSettings);
        }

        private void RecycleRollbackFile(bool keepRollbackFile)
        {

            // The marker is inactive and we hold the exclusive handle. Keep
            // the approved identity across automatic log recycling on reopen.
            if (keepRollbackFile)
            {
                _fsRollback.SetLength(0);
                DurabilityTestHooks.Hit("recovery.rollback.recycled");
                return;
            }

            _fsRollback.Dispose();
            File.Delete(_fileName + ".rol");
            _fsRollback = OpenFile(_fileName + ".rol");
            DurabilityTestHooks.Hit("recovery.rollback.recycled");
        }

        private void RestoreInitRollback(bool requireCompleteLog)
        {
            List<StartupRollbackRecord> records;
            if (requireCompleteLog)
            {
                // Validate the entire active range before applying any before-image.
                // A partial copy cannot be repaired by replaying only its prefix.
                if (eofRollback < 0)
                    throw new InvalidDataException($"Invalid DBreeze rollback length: '{_fileName}.rhp'.");
                records = ReadRestoreRecords(_fsRollback, _physicalDataLength, eofRollback, DefaultPointerLen);
            }
            else
            {
                try
                {
                    records = ReadStartupRollbackRecords(_fsRollback, eofRollback, DefaultPointerLen);
                }
                catch (InvalidDataException)
                {
                    RestoreInitRollbackLegacyCompatible();
                    return;
                }
                catch (EndOfStreamException)
                {
                    RestoreInitRollbackLegacyCompatible();
                    return;
                }
            }

            byte[] copyBuffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try
            {
                for (int i = records.Count - 1; i >= 0; i--)
                {
                    StartupRollbackRecord record = records[i];
                    long remaining = record.Length;
                    long sourceOffset = record.RollbackOffset;
                    long destinationOffset = record.DataOffset;
                    while (remaining > 0)
                    {
                        int chunk = remaining > 64 * 1024 ? 64 * 1024 : (int)remaining;
                        ReadExactlyAt(_fsRollback, copyBuffer, 0, chunk, sourceOffset);
                        WriteDataAt(copyBuffer, 0, chunk, destinationOffset);
                        remaining -= chunk;
                        sourceOffset += chunk;
                        destinationOffset += chunk;
                    }
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(copyBuffer);
            }

            FlushFile(_fsData);
            DurabilityTestHooks.Hit("recovery.data.flushed");
        }

        private static List<StartupRollbackRecord> ReadStartupRollbackRecords(FileStream rollback, long end, int width)
        {
            int headerLength = 1 + width + 4;
            byte[] header = new byte[headerLength];
            List<StartupRollbackRecord> records = new List<StartupRollbackRecord>();
            long rollbackPosition = 0;

            while (rollbackPosition < end)
            {
                if (end - rollbackPosition < headerLength)
                    throw new InvalidDataException("Incomplete rollback record header.");

                ReadExactlyAt(rollback, header, 0, header.Length, rollbackPosition);
                if (header[0] != 1)
                    throw new InvalidDataException("Unknown rollback protocol.");

                ulong targetOffset = 0;
                for (int i = 0; i < width; i++)
                    targetOffset = (targetOffset << 8) | header[1 + i];

                uint dataLength = 0;
                int lengthOffset = 1 + width;
                for (int i = 0; i < 4; i++)
                    dataLength = (dataLength << 8) | header[lengthOffset + i];

                if (targetOffset > Int64.MaxValue)
                    throw new InvalidDataException("Rollback target offset is too large.");

                long payloadOffset = rollbackPosition + headerLength;
                long recordEnd = payloadOffset + dataLength;
                if (recordEnd < rollbackPosition || recordEnd > end)
                    throw new InvalidDataException("Incomplete rollback record payload.");
                if ((long)targetOffset > Int64.MaxValue - dataLength)
                    throw new InvalidDataException("Rollback target range is too large.");

                records.Add(new StartupRollbackRecord
                {
                    DataOffset = (long)targetOffset,
                    RollbackOffset = payloadOffset,
                    Length = dataLength
                });

                rollbackPosition = recordEnd;
            }

            return records;
        }

        private void RestoreInitRollbackLegacyCompatible()
        {
            int headerLength = 1 + DefaultPointerLen + 4;
            byte[] header = new byte[headerLength];
            long rollbackPosition = 0;
            byte[] pendingBufferedWrite = null;
            long pendingBufferedWriteOffset = 0;
            if (eofRollback < 0)
            {
                if (GetLength(_fsRollback) == 0 && unchecked((int)eofRollback) == 0)
                {
                    FlushFile(_fsData);
                    DurabilityTestHooks.Hit("recovery.data.flushed");
                    return;
                }
                throw new InvalidDataException("Negative rollback marker.");
            }
            long rollbackLength = GetLength(_fsRollback);
            long readableEnd = eofRollback < rollbackLength ? eofRollback : rollbackLength;

            byte[] copyBuffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try
            {
                while (rollbackPosition < readableEnd)
                {
                    if (readableEnd - rollbackPosition < headerLength)
                    {
                        ReadExactlyAt(_fsRollback, header, 0, 1, rollbackPosition);
                        if (header[0] != 1)
                            throw new InvalidDataException("Unknown rollback protocol.");
                        break;
                    }

                    ReadExactlyAt(_fsRollback, header, 0, header.Length, rollbackPosition);
                    if (header[0] != 1)
                        throw new InvalidDataException("Unknown rollback protocol.");

                    ulong targetOffset = 0;
                    for (int i = 0; i < DefaultPointerLen; i++)
                        targetOffset = (targetOffset << 8) | header[1 + i];

                    uint dataLength = 0;
                    int lengthOffset = 1 + DefaultPointerLen;
                    for (int i = 0; i < 4; i++)
                        dataLength = (dataLength << 8) | header[lengthOffset + i];

                    long payloadOffset = rollbackPosition + headerLength;
                    long recordEnd = payloadOffset + dataLength;
                    if (recordEnd < rollbackPosition || recordEnd > readableEnd)
                        break;
                    if (targetOffset > Int64.MaxValue || (long)targetOffset > Int64.MaxValue - dataLength)
                        throw new ArgumentOutOfRangeException("targetOffset");

                    long sourceOffset = payloadOffset;
                    if (pendingBufferedWrite != null)
                    {
                        WriteDataAt(pendingBufferedWrite, 0, pendingBufferedWrite.Length, pendingBufferedWriteOffset);
                        FlushFile(_fsData);
                        pendingBufferedWrite = null;
                    }

                    // The baseline FileStream retained the final sub-buffer write when a later
                    // protocol error escaped the constructor. Preserve that observable legacy
                    // corruption behaviour even though this implementation uses RandomAccess.
                    if (dataLength < 8192)
                    {
                        pendingBufferedWrite = new byte[(int)dataLength];
                        pendingBufferedWriteOffset = (long)targetOffset;
                        ReadExactlyAt(_fsRollback, pendingBufferedWrite, 0, pendingBufferedWrite.Length, sourceOffset);
                    }
                    else
                    {
                        long remaining = dataLength;
                        long destinationOffset = (long)targetOffset;
                        while (remaining > 0)
                        {
                            int chunk = remaining > 64 * 1024 ? 64 * 1024 : (int)remaining;
                            ReadExactlyAt(_fsRollback, copyBuffer, 0, chunk, sourceOffset);
                            WriteDataAt(copyBuffer, 0, chunk, destinationOffset);
                            remaining -= chunk;
                            sourceOffset += chunk;
                            destinationOffset += chunk;
                        }
                        FlushFile(_fsData);
                    }

                    rollbackPosition = recordEnd;
                }

                if (pendingBufferedWrite != null)
                    WriteDataAt(pendingBufferedWrite, 0, pendingBufferedWrite.Length, pendingBufferedWriteOffset);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(copyBuffer);
            }

            FlushFile(_fsData);
            DurabilityTestHooks.Hit("recovery.data.flushed");

        }
        #endregion

        #region "NET FLUSH"
        public static void NET_Flush(FileStream mfs)
        {
            mfs.Flush();
            RandomAccess.FlushToDisk(mfs.SafeFileHandle);
        }

        private void FlushFile(FileStream stream)
        {
            long started = WritePathDiagnostics.FlushStarted();
            try
            {
                NET_Flush(stream);
#if DBREEZE_DURABILITY_TEST_HOOKS
                Action<string, byte[]> durableFileHandler = DurabilityTestHooks.DurableFileHandler;
                if (durableFileHandler != null)
                {
                    long length = GetLength(stream);
                    if (length > Int32.MaxValue)
                        throw new InvalidOperationException("Durability shadow fixture exceeds 2 GiB.");
                    byte[] durableBytes = GC.AllocateUninitializedArray<byte>((int)length);
                    ReadExactlyAt(stream, durableBytes, 0, durableBytes.Length, 0);
                    durableFileHandler(stream.Name, durableBytes);
                }
#endif
            }
            finally { WritePathDiagnostics.FlushFinished(started, _isTransactionJournal); }
        }

        private static FileStream OpenFile(string path, FileMode mode = FileMode.OpenOrCreate)
        {
            return new FileStream(path, new FileStreamOptions
            {
                Access = FileAccess.ReadWrite,
                Mode = mode,
                Share = FileShare.None,
                BufferSize = 1,
                // The shared read lane supplies the historical 8 KiB locality. Keeping the OS
                // random-access hint here disables useful cache-manager read-ahead for trie walks.
                // Explicit NET_Flush barriers define durability. WriteThrough duplicated those
                // barriers for every positioned write and made small durable batches needlessly
                // synchronous before their actual commit point.
                Options = FileOptions.None
            });
        }

        private static long GetLength(FileStream stream) => RandomAccess.GetLength(stream.SafeFileHandle);

        private void InvalidateCommittedMappedView()
        {
            DisposeCommittedMappedView();
            _committedMappingAttemptVersion = -1;
            // Opening the OS mapping can dominate an occasional point lookup
            // after Commit. Let sustained reads amortize the setup cost.
            Volatile.Write(ref _largeReadWarmup, _allowScanMapping && eofData > ViewSize ? LargeViewWarmupProbes : 0);
        }

        private void EnsureCommittedMappedView()
        {
            long mutationVersion = Volatile.Read(ref _mutationVersion);
            if (_committedMappedView != null ||
                (Volatile.Read(ref _committedMappingAttemptVersion) == mutationVersion &&
                    (!_waitingForViewBudget || !_mappedReadBudget.HasSpace)))
                return;

            if (Volatile.Read(ref _largeReadWarmup) > 0)
            {
                Interlocked.Decrement(ref _largeReadWarmup);
                return;
            }

            using (AcquireWriteLock(mapping: true))
            {
                mutationVersion = _mutationVersion;
                if (_committedMappedView != null ||
                    (_committedMappingAttemptVersion == mutationVersion &&
                        (!_waitingForViewBudget || !_mappedReadBudget.HasSpace)))
                    return;

                // Do not recreate a view after every write-only commit. The first committed
                // point read or scattered scan creates it. A full shared budget
                // can recover without a write when another table closes.
                _waitingForViewBudget = false;
                _committedMappingAttemptVersion = mutationVersion;

                long length = eofData;
                if (_committedMappingDisabledForTesting || !Environment.Is64BitProcess ||
                    _fsData == null || length <= 0 || _rollbackCache.Count != 0 ||
                    TransactionalCommitIsStarted)
                    return;

                // All mapped paths check the end of the actual view. With a
                // partial grant the rest stays on the regular buffered path.
                length = _mappedReadBudget.Reserve(length);
                if (length == 0)
                {
                    _waitingForViewBudget = true;
                    return;
                }
                _committedMappedReservation = length;
                try
                {
                    _committedMappedFile = MemoryMappedFile.CreateFromFile(_fsData, null, 0,
                        MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: true);
                    if (length > ViewSize)
                        _additionalViews = new MemoryMappedViewAccessor[(length - 1) / ViewSize];
                    _committedMappedView = CreateReadView(0, Math.Min(length, ViewSize));
                    _committedMappedLength = length;
                    WritePathDiagnostics.MappingCreated();
                    if (_allowScanMapping) PublishPointGates();
                }
                catch (Exception exception) when (MappingUnavailable(exception))
                {
                    CommittedReadDiagnostics.MappedCreateFailure();
                }
                finally
                {
                    if (_committedMappedView == null)
                        DisposeCommittedMappedView();
                }
            }
        }

        private void DisposeCommittedMappedView()
        {
            bool hadMapping = _committedMappedView != null || _committedMappedFile != null;
            if (_additionalViews != null)
            {
                foreach (var view in _additionalViews) ReleaseReadView(view);
                _additionalViews = null;
                _additionalViewFailed = false;
            }
            ReleaseReadView(_committedMappedView);
            _committedMappedView = null;
            _committedMappedFile?.Dispose();
            _committedMappedFile = null;
            _committedMappedLength = 0;
            if (_committedMappedReservation != 0)
            {
                _mappedReadBudget.Release(_committedMappedReservation);
                _committedMappedReservation = 0;
            }
            if (hadMapping)
                WritePathDiagnostics.MappingDisposed();
        }

        private void DisableCommittedMappingForTesting()
        {
            using (AcquireWriteLock())
            {
                _committedMappingDisabledForTesting = true;
                InvalidateCommittedMappedView();
            }
        }

        private bool TryReadCommittedMapped(long offset, int count, out byte[] result)
        {
            result = null;
            if (offset < 0)
                throw new ArgumentOutOfRangeException(nameof(offset));
            if (count < 0)
                throw new ArgumentOutOfRangeException(nameof(count));

            EnsureCommittedMappedView();

            using (AcquireReadLock())
            {
                if (_committedMappedView == null || _rollbackCache.Count != 0 ||
                    TransactionalCommitIsStarted)
                {
                    CommittedReadDiagnostics.MappedFallback();
                    return false;
                }

                int length = GetReadLength(offset, count, eofData);
                if (length == 0)
                {
                    result = Array.Empty<byte>();
                    return true;
                }
                if (offset > _committedMappedLength - length)
                {
                    CommittedReadDiagnostics.MappedFallback();
                    return false;
                }

                result = GC.AllocateUninitializedArray<byte>(length);
                ReadCommittedMappedCore(offset, result);
                return true;
            }
        }

        internal byte[] TableReadCommittedPoint(long offset, int count)
        {
            if (TryReadCommittedMapped(offset, count, out byte[] result))
                return result;
            return Table_Read(useCache: true, offset, count,
                recordContinuation: false, recordOffset: 0);
        }

        private bool TryReadCommittedMapped(long offset, scoped Span<byte> destination, out long epoch)
        {
            epoch = 0;
            EnsureCommittedMappedView();

            using (AcquireReadLock())
            {
                if (_committedMappedView == null || _rollbackCache.Count != 0 ||
                    TransactionalCommitIsStarted || offset < 0 ||
                    offset > eofData - destination.Length ||
                    offset > _committedMappedLength - destination.Length)
                {
                    CommittedReadDiagnostics.MappedFallback();
                    return false;
                }

                ReadCommittedMappedCore(offset, destination);
                epoch = CommittedReadEpoch;
                return true;
            }
        }

        // Reserve a contiguous prefix once. Back it with aligned read-only
        // views on demand so the OS need not provision one enormous accessor
        // just to read a few keys. A record may span several views.
        private const int ViewSize = 1 << 30;
        private MemoryMappedViewAccessor[] _additionalViews;
        private bool _additionalViewFailed;

        private static bool MappingUnavailable(Exception exception) =>
            exception is IOException || exception is UnauthorizedAccessException ||
            exception is PlatformNotSupportedException || exception is NotSupportedException ||
            exception is ArgumentException || exception is OutOfMemoryException;

        private MemoryMappedViewAccessor CreateReadView(long start, long length)
        {
            var view = _committedMappedFile.CreateViewAccessor(start, length, MemoryMappedFileAccess.Read);
            CommittedReadDiagnostics.ChangeMappedVirtualBytes(view.Capacity);
            return view;
        }

        private static void ReleaseReadView(MemoryMappedViewAccessor view)
        {
            if (view == null) return;
            CommittedReadDiagnostics.ChangeMappedVirtualBytes(-view.Capacity);
            view.Dispose();
        }

        // All callers already exclude writes, disposal and mapping replacement.
        // Never acquire storage locks or invoke callbacks inside the array lock.
        private MemoryMappedViewAccessor GetAdditionalView(int index)
        {
            var views = _additionalViews;
            var view = Volatile.Read(ref views[index]);
            if (view != null || Volatile.Read(ref _additionalViewFailed)) return view;
            lock (views)
            {
                view = views[index];
                if (view != null || _additionalViewFailed) return view;
                long start = (long)(index + 1) * ViewSize;
                try
                {
                    view = CreateReadView(start, Math.Min(ViewSize, _committedMappedLength - start));
                    Volatile.Write(ref views[index], view);
                    return view;
                }
                catch (Exception exception) when (MappingUnavailable(exception))
                {
                    // Keep the usable views. Retry unavailable regions after
                    // the next mapping invalidation, not on every row.
                    Volatile.Write(ref _additionalViewFailed, true);
                    CommittedReadDiagnostics.MappedCreateFailure();
                    return null;
                }
            }
        }

        private void ReadCommittedMappedCore(long offset, scoped Span<byte> destination)
        {
            if (offset <= ViewSize - destination.Length)
            {
                CopyFromView(_committedMappedView, offset, destination);
                return;
            }

            while (!destination.IsEmpty)
            {
                int region = (int)(offset / ViewSize);
                int local = (int)(offset % ViewSize);
                int count = Math.Min(destination.Length, ViewSize - local);
                var view = region == 0 ? _committedMappedView : GetAdditionalView(region - 1);
                var part = destination.Slice(0, count);
                if (view != null)
                    CopyFromView(view, local, part);
                else
                {
                    CommittedReadDiagnostics.MappedFallback();
                    ReadExactlyAt(_fsData, part, offset);
                }
                destination = destination.Slice(count);
                offset += count;
            }
        }

        private static void CopyFromView(MemoryMappedViewAccessor view, long offset, scoped Span<byte> destination)
        {
            ulong viewOffset = checked((ulong)(view.PointerOffset + offset));
            view.SafeMemoryMappedViewHandle.ReadSpan(viewOffset, destination);
            CommittedReadDiagnostics.MappedRead(destination.Length);
        }

        private static void WriteAt(FileStream stream, byte[] buffer, int bufferOffset, int count,
            long fileOffset, bool rollback = false)
        {
            RandomAccess.Write(stream.SafeFileHandle, new ReadOnlySpan<byte>(buffer, bufferOffset, count), fileOffset);
            WritePathDiagnostics.Write(count, rollback);
        }

        private void WriteDataAt(byte[] buffer, int bufferOffset, int count, long fileOffset)
        {
            WriteAt(_fsData, buffer, bufferOffset, count, fileOffset);
            long end = checked(fileOffset + count);
            if (end > _physicalDataLength)
                _physicalDataLength = end;

            // A positioned write may replace bytes already held by another reader thread.
            // Versioning invalidates those pages without retaining references to this FSR.
            InvalidateReadCache();
        }

        private void InvalidateReadCache()
        {
            unchecked
            {
                _mutationVersion++;
                if (_mutationVersion == 0)
                    _mutationVersion = 1;
            }

            _sharedReadBufferLength = 0;
            _sharedReadBufferMutationVersion = 0;
            _sharedReadBufferIsBackward = false;
            _scatterScore = 0;
            _lastJumpBackwards = false;
        }

        private static void ReadExactlyAt(FileStream stream, byte[] buffer, int bufferOffset, int count, long fileOffset)
        {
            ReadExactlyAt(stream, new Span<byte>(buffer, bufferOffset, count), fileOffset);
        }

        private static void ReadExactlyAt(FileStream stream, Span<byte> destination, long fileOffset)
        {
            while (!destination.IsEmpty)
            {
                int read = RandomAccess.Read(stream.SafeFileHandle, destination, fileOffset);
                if (read == 0)
                    throw new EndOfStreamException("Unexpected end of storage stream.");
                CommittedReadDiagnostics.RandomAccessRead(read);
                destination = destination.Slice(read);
                fileOffset += read;
            }
        }

        private static void ReadExactlySequential(FileStream stream, byte[] buffer, int bufferOffset, int count,
            long fileOffset)
        {
            stream.Position = fileOffset;
            Span<byte> destination = new Span<byte>(buffer, bufferOffset, count);
            while (!destination.IsEmpty)
            {
                int read = stream.Read(destination);
                if (read == 0)
                    throw new EndOfStreamException("Unexpected end of storage stream.");
                destination = destination.Slice(read);
            }
        }
        #endregion

        #region "RestoreTableFromTheOtherTable"

        /// <summary>
        ///
        /// </summary>
        /// <param name="newTableFullPath"></param>
        public void RestoreTableFromTheOtherTable(string newTableFullPath)
        {
            var files = new RestoreFiles(newTableFullPath, _fileName);
            RestoreFromDisk(files);
            files.CheckCleanup();
        }

        internal static FileStream OpenExternalRestoreSource(RestoreFiles files) =>
            OpenValidatedSource(files.Source[0], new TrieSettings());

        private void CloseStorageStreams()
        {
            DisposeCommittedMappedView();
            _fsData?.Dispose();
            _fsData = null;
            _fsRollback?.Dispose();
            _fsRollback = null;
            _fsRollbackHelper?.Dispose();
            _fsRollbackHelper = null;
        }

        private void ResetBuffers()
        {
            _randBuf.Clear();
            unchecked { CommittedReadEpoch++; }
            _rollbackCache.Clear();
            usedBufferSize = 0;
            eofRollback = 0;
            eofData = 0;
            _physicalDataLength = 0;
            InvalidateReadCache();
            TransactionalCommitIsStarted = false;
            _seqBuf.Clear(true);
        }
        #endregion

        #region "Recreate Files"

        internal sealed class RetainedSystemSettings : SystemFileSettings { }

        // The journal owner has finalized the decisions, or the deferred
        // indexer found an empty queue on startup. Keep the three handles
        // and commit an empty root before trimming the unused tail.
        private void ResetEmptySystemTable()
        {
            int length = _trieSettings.ROOT_SIZE;
            Table_WriteByOffset(0L, new byte[length]);
            Commit();
            DurabilityTestHooks.Hit("journal.empty-root.committed");

            using (AcquireWriteLock())
            {
                InvalidateCommittedMappedView();
                _fsData.SetLength(length);
                DurabilityTestHooks.Hit("journal.tail.trimmed");
                _fsRollback.SetLength(0);
                DurabilityTestHooks.Hit("journal.rollback.trimmed");
                _fsRollbackHelper.SetLength(0);
                DurabilityTestHooks.Hit("journal.helper.trimmed");
                ResetBuffers();
                eofData = _physicalDataLength = length;
                Volatile.Write(ref _storageFixTimeTicks, DateTime.UtcNow.Ticks);
            }
        }

        /// <summary>
        ///
        /// </summary>
        public void RecreateFiles()
        {
            if (_trieSettings is RetainedSystemSettings)
            {
                ResetEmptySystemTable();
                return;
            }
            using (AcquireWriteLock())
            {
                DisposeCommittedMappedView();
                if (_fsData != null)
                {
                    _fsData.Dispose();
                    _fsData = null;
                }

                if (_fsRollback != null)
                {
                    _fsRollback.Dispose();
                    _fsRollback = null;
                }

                if (_fsRollbackHelper != null)
                {
                    _fsRollbackHelper.Dispose();
                    _fsRollbackHelper = null;
                }

                _randBuf.Clear();
                unchecked { CommittedReadEpoch++; }
                _rollbackCache.Clear();
                usedBufferSize = 0;
                eofRollback = 0;
                eofData = 0;
                _physicalDataLength = 0;
                InvalidateReadCache();
                TransactionalCommitIsStarted = false;
                _seqBuf.Clear(true);

                File.Delete(this._fileName);
                File.Delete(this._fileName + ".rol");
                File.Delete(this._fileName + ".rhp");

                InitFiles(mode: _trieSettings is PinnedSettings ? FileMode.CreateNew : FileMode.OpenOrCreate);

            }
        }
        #endregion



        /// <summary>
        /// Must be called from lock_fs
        /// </summary>
        void FlushSequentialBuffer()
        {

            if (_seqBuf.EOF == 0)
                return;

            long pos = _physicalDataLength;
            WriteDataAt(_seqBuf.RawBuffer, 0, _seqBuf.EOF, pos);

            if (_backupIsActive)
            {
                this._configuration.Backup.WriteBackupElement(ulFileName, 0, pos, _seqBuf.RawBuffer, 0, _seqBuf.EOF);
            }

            _seqBuf.Clear(false);
        }


        /// <summary>
        ///
        /// </summary>
        /// <param name="data"></param>
        /// <returns></returns>
        public byte[] Table_WriteToTheEnd(byte[] data)
        {
            ArgumentNullException.ThrowIfNull(data);

            long position = 0;
            byte[] encodedPosition = null;

            /* Emulation of the direct write to the disk without sequential cache */

            //_fsData.Position = position = _fsData.Length;
            //_fsData.Write(data, 0, data.Length);

            //return ((ulong)position).To_8_bytes_array_BigEndian().Substring(8 - DefaultPointerLen, DefaultPointerLen);

            /**************************************************************/



            using (AcquireWriteLock())
            {
                //case when incoming data bigger then buffer, we clean buffer and write data directly to the disk

                if (data.Length > _seqBufCapacity)
                {
                    FlushSequentialBuffer();
                    position = _physicalDataLength;
                    encodedPosition = EncodePointer(position);
                    checked { _ = position + data.Length; }
                    WriteDataAt(data, 0, data.Length, position);

                    if (_backupIsActive)
                        _configuration.Backup.WriteBackupElement(ulFileName, 0, position, data);

                    return encodedPosition;
                }

                //Time to clean buffer
                if (data.Length > _seqBufCapacity - _seqBuf.EOF)
                {
                    FlushSequentialBuffer();
                }

                //Writing into buffer

                position = checked(_physicalDataLength + _seqBuf.EOF);
                encodedPosition = EncodePointer(position);

                _seqBuf.Write_ToTheEnd(data);

                //eofData (ptr to the end of file before current commit) will be increased only after flush

            }

            return encodedPosition;
        }

        /// <summary>
        ///
        /// </summary>
        /// <param name="offset"></param>
        /// <param name="data"></param>
        public void Table_WriteByOffset(byte[] offset, byte[] data)
        {
            Table_WriteByOffset((long)offset.DynamicLength_To_UInt64_BigEndian(), data);
        }

        /// <summary>
        ///
        /// </summary>
        /// <param name="offset"></param>
        /// <param name="data"></param>
        public void Table_WriteByOffset(long offset, byte[] data) =>
            WriteByOffset(offset, data, copyInput: false);

        internal void WriteByOffset(long offset, byte[] data, bool copyInput)
        {

            /* Emulation of the direct save without random cache */
            //lock (lock_fs)
            //{
            //    FlushSequentialBuffer();
            //    _fsData.Position = offset;
            //    _fsData.Write(data, 0, data.Length);
            //}

            //Console.WriteLine("yeah");
            //return;
            /******************************************************/


            //DB RULE1. We cant update and go out of the end of file
            //!! ALL throw new Exception must be taken away after testS
            //!! This is a cutted implementation for DBreeze we dont take care buffer elements overlapping (start+len U some elements -> should be not possible)
            //overwriting partly file and partly sequential buffer is not allowed

            if (data == null || data.Length == 0)
            {
                throw new Exception("FSR.WriteByOffset: data == null || data.Length == 0");
            }

            using (AcquireWriteLock())
            {
                if (offset < 0 || offset > Int64.MaxValue - data.Length)
                    throw new ArgumentOutOfRangeException(nameof(offset));
                long writeEnd = offset + data.Length;
                long dataLength = _physicalDataLength;

                if (offset >= dataLength)
                {
                    if (writeEnd > checked(dataLength + _seqBuf.EOF))
                        throw new ArgumentOutOfRangeException(nameof(offset));
                    //Overwriting sequential buffer
                    _seqBuf.Write_ByOffset(Convert.ToInt32(offset - dataLength), data);
                    return;
                }

                if (offset < dataLength && writeEnd > dataLength)
                {
                    throw new Exception("FSR.WriteByOffset: offset < _fsData.Length && offset + data.Length > _fsData.Length");
                }

                if (writeEnd > checked(dataLength + _seqBuf.EOF))
                {
                    //DB RULE1. We cant update and go out of the end of file. Only if we write into empty file root in the beginning
                    throw new Exception("FSR.WriteByOffset: offset + data.Length > (_fsData.Length + seqEOF)");
                }

                if (copyInput)
                    _randBuf.AddSnapshot(offset, data);
                else
                    _randBuf.Add(offset, data);
                usedBufferSize = checked(usedBufferSize + data.Length);

                // A user trie repeatedly rewrites the same nodes while growing.
                // Bound pending ranges, while charging every write to the byte limit.
                // Direct storage clients and backup retain their original flush points.
                int pending = _countPendingSegments ? _randBuf.Count : _randBuf.WriteOperations;
                // Once thousands of distinct before-images are on file, group
                // more small writes per durable marker. Keep the byte cap.
                int limit = _countPendingSegments && _rollbackCache.Count >= 4096
                    ? 4096 : maxRandomElementsCount;
                if (usedBufferSize >= maxRandomBufferSize || pending > limit)
                    FlushRandomBuffer();
            }
        }

        /// <summary>
        /// Is called only from lock_fs and must be finished by calling NET_Flush
        /// </summary>
        void FlushRandomBuffer()
        {
            if (_randBuf.Count == 0)
            {
                return;
            }

            //First we write all data into rollback file and helper, calling flush on rollback
            //then updating data of data file but dont call update
            //clearing random buffer

            bool flushRollback = false;

            //first loop for saving rollback data
            for (int i = 0; i < _randBuf.Count; i++)
            {
                ref readonly BufferedWriteSet.Segment segment = ref _randBuf.GetSegment(i);
                if (PreserveRollbackRange(segment.Offset, segment.Length))
                    flushRollback = true;
            }

            if (flushRollback)
            {
                DurabilityTestHooks.Hit("storage.rollback.written");

                //Flushing rollback
                FlushFile(_fsRollback);
                DurabilityTestHooks.Hit("storage.rollback.flushed");

                //Writing into helper
                byte[] marker = eofRollback.To_8_bytes_array_BigEndian();
                WriteAt(_fsRollbackHelper, marker, 0, marker.Length, 0);
                DurabilityTestHooks.Hit("storage.active-marker.written");

                //Flushing rollback helper
                FlushFile(_fsRollbackHelper);
                DurabilityTestHooks.Hit("storage.active-marker.flushed");


                if (_backupIsActive)
                {
                    this._configuration.Backup.WriteBackupElement(ulFileName, 2, 0, marker);
                    this._configuration.Backup.Flush();
                }
            }

            WriteRandomDataSegments();
            DurabilityTestHooks.Hit("storage.data.written");

            //No flush of data file, it will be done on Flush()

            _randBuf.Clear();
            usedBufferSize = 0;
        }

        private void WriteRandomDataSegments()
        {
            const int maximalCoalescedWrite = 1024 * 1024;
            int index = 0;
            while (index < _randBuf.Count)
            {
                ref readonly BufferedWriteSet.Segment first = ref _randBuf.GetSegment(index);
                int endIndex = index + 1;
                int totalLength = first.Length;
                long expectedOffset = first.End;
                while (endIndex < _randBuf.Count)
                {
                    ref readonly BufferedWriteSet.Segment next = ref _randBuf.GetSegment(endIndex);
                    if (next.Offset != expectedOffset || totalLength > maximalCoalescedWrite - next.Length)
                        break;
                    totalLength += next.Length;
                    expectedOffset = next.End;
                    endIndex++;
                }

                if (endIndex == index + 1)
                {
                    WriteDataAt(first.Buffer, first.BufferOffset, first.Length, first.Offset);
                }
                else
                {
                    byte[] contiguous = ArrayPool<byte>.Shared.Rent(totalLength);
                    try
                    {
                        int targetOffset = 0;
                        for (int segmentIndex = index; segmentIndex < endIndex; segmentIndex++)
                        {
                            ref readonly BufferedWriteSet.Segment segment = ref _randBuf.GetSegment(segmentIndex);
                            segment.Buffer.AsSpan(segment.BufferOffset, segment.Length)
                                .CopyTo(contiguous.AsSpan(targetOffset));
                            targetOffset += segment.Length;
                        }
                        WriteDataAt(contiguous, 0, totalLength, first.Offset);
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(contiguous);
                    }
                }

                // Backup retains the historical logical segment sequence even when adjacent
                // physical writes were coalesced.
                if (_backupIsActive)
                {
                    for (int segmentIndex = index; segmentIndex < endIndex; segmentIndex++)
                    {
                        ref readonly BufferedWriteSet.Segment segment = ref _randBuf.GetSegment(segmentIndex);
                        _configuration.Backup.WriteBackupElement(ulFileName, 0, segment.Offset,
                            segment.Buffer, segment.BufferOffset, segment.Length);
                    }
                }

                index = endIndex;
            }
        }

        private byte[] EncodePointer(long position)
        {
            if (position < 0)
                throw new ArgumentOutOfRangeException(nameof(position));

            byte[] pointer = GC.AllocateUninitializedArray<byte>(DefaultPointerLen);
            ulong value = (ulong)position;
            for (int i = pointer.Length - 1; i >= 0; i--)
            {
                pointer[i] = (byte)value;
                value >>= 8;
            }
            if (value != 0)
                throw new InvalidOperationException("Storage position does not fit configured pointer length.");
            return pointer;
        }

        private bool PreserveRollbackRange(long dataOffset, int length)
        {
            long end = checked(dataOffset + length);
            long cursor = dataOffset;
            bool appended = false;

            while (cursor < end)
            {
                _rollbackCache.Seek(cursor, out int page, out int slot);
                long nextCoveredStart = end;
                if (_rollbackCache.Get(page, slot, out var saved))
                {
                    if (saved.Offset <= cursor)
                    {
                        cursor = saved.End;
                        continue;
                    }
                    nextCoveredStart = Math.Min(end, saved.Offset);
                }

                AppendRollbackRecord(cursor, checked((int)(nextCoveredStart - cursor)), page, slot);
                appended = true;
                cursor = nextCoveredStart;
            }

            return appended;
        }

        private void AppendRollbackRecord(long dataOffset, int length, int page, int slot)
        {
            int headerLength = 1 + DefaultPointerLen + 4;
            byte[] record = GC.AllocateUninitializedArray<byte>(checked(headerLength + length));
            record[0] = 1;

            ulong encodedOffset = (ulong)dataOffset;
            for (int i = DefaultPointerLen; i > 0; i--)
            {
                record[i] = (byte)encodedOffset;
                encodedOffset >>= 8;
            }
            if (encodedOffset != 0)
                throw new InvalidOperationException("Storage offset does not fit configured pointer length.");

            uint encodedLength = (uint)length;
            int lengthOffset = 1 + DefaultPointerLen;
            record[lengthOffset] = (byte)(encodedLength >> 24);
            record[lengthOffset + 1] = (byte)(encodedLength >> 16);
            record[lengthOffset + 2] = (byte)(encodedLength >> 8);
            record[lengthOffset + 3] = (byte)encodedLength;

            ReadExactlyAt(_fsData, record, headerLength, length, dataOffset);

            long recordOffset = eofRollback;
            WriteAt(_fsRollback, record, 0, record.Length, recordOffset, rollback: true);
            if (_backupIsActive)
                _configuration.Backup.WriteBackupElement(ulFileName, 1, recordOffset, record);

            _rollbackCache.Insert(page, slot, new RollbackRecord(dataOffset, recordOffset + headerLength, length));
            eofRollback = checked(recordOffset + record.Length);
        }

        /// <summary>
        ///
        /// </summary>
        /// <param name="useCache"></param>
        /// <param name="offset"></param>
        /// <param name="count"></param>
        /// <returns></returns>
        public byte[] Table_Read(bool useCache, byte[] offset, int count)
        {
            return Table_Read(useCache, (long)offset.DynamicLength_To_UInt64_BigEndian(), count);
        }



        /// <summary>
        ///
        /// </summary>
        /// <param name="useCache"></param>
        /// <param name="offset"></param>
        /// <param name="count"></param>
        /// <returns></returns>
        public byte[] Table_Read(bool useCache, long offset, int count)
        {
            return Table_Read(useCache, offset, count, false, 0);
        }

        internal byte[] Table_ReadRecordContinuation(bool useCache, long recordOffset, long offset, int count)
        {
            return Table_Read(useCache, offset, count, useCache, recordOffset);
        }

        internal bool TryTableReadCommittedInto(long offset, scoped Span<byte> destination, out long epoch, bool point = true)
        {
            epoch = 0;
            if (offset < 0)
                throw new ArgumentOutOfRangeException(nameof(offset));
            if (destination.IsEmpty)
                return true;

            if (point && (TryPointCopy(offset, destination, out epoch) ||
                TryReadCommittedMapped(offset, destination, out epoch)))
                return true;

            if (Monitor.TryEnter(_sharedReadLane))
            {
                CommittedReadDiagnostics.SharedRead();
                try
                {
                    if (_rollbackCache.Count != 0 || TransactionalCommitIsStarted ||
                        offset > eofData - destination.Length)
                        return false;

                    ReadFromSharedBuffer(offset, destination, eofData,
                        recordContinuation: false, recordOffset: 0);
                    epoch = CommittedReadEpoch;
                    return true;
                }
                finally
                {
                    Monitor.Exit(_sharedReadLane);
                }
            }

            CommittedReadDiagnostics.ContendedRead();
            using (AcquireReadLock())
            {
                if (_rollbackCache.Count != 0 || TransactionalCommitIsStarted ||
                    offset > eofData - destination.Length)
                    return false;

                if (!TryReadContendedWindow(offset, destination, eofData,
                    recordContinuation: false, recordOffset: 0))
                    ReadExactlyAt(_fsData, destination, offset);
                epoch = CommittedReadEpoch;
                return true;
            }
        }

        internal byte[] ReadCommittedProbe(long offset, int count, out long epoch, bool point = false)
        {
            EnterRecordRead(point, count, out bool shared, out bool mapped);
            try
            {
                epoch = CommittedReadEpoch;
                return ReadRecord(offset, count, shared, mapped, -1);
            }
            finally { ExitRecordRead(shared); }
        }

        internal byte[] ExpandCommittedRecord(long record, byte[] data, long epoch,
            bool point, ref ValueRecordHeader header)
        {
            EnterRecordRead(point, header.RecordSize, out bool shared, out bool mapped);
            try
            {
                if (epoch != CommittedReadEpoch)
                {
                    data = ReadRecord(record, 111, shared, mapped, -1);
                    header = new ValueRecordHeader(data);
                }
                DurabilityTestHooks.Hit("read.record-header");
                return data == null || header.RecordSize > data.Length
                    ? ReadRecord(record, header.RecordSize, shared, mapped, record) : data;
            }
            finally { ExitRecordRead(shared); }
        }

        internal byte[] ReadCommittedPayload(long record, long epoch, bool point,
            ref ValueRecordHeader header, out byte[] refreshedKey)
        {
            EnterRecordRead(point, header.ValueSize, out bool shared, out bool mapped);
            try
            {
                refreshedKey = epoch != CommittedReadEpoch
                    ? CommittedValueRead.RefreshKey(new CommittedRecordRead(this, shared, mapped, CommittedReadEpoch), record, ref header) : null;
                DurabilityTestHooks.Hit("read.record-header");
                return header.IsNull ? null : header.ValueSize == 0 ? Array.Empty<byte>() :
                    ReadRecord(checked(record + header.Size + header.KeySize), header.ValueSize, shared, mapped, record);
            }
            finally { ExitRecordRead(shared); }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        internal void EnterRecordRead(bool point, int countHint, out bool shared, out bool mapped)
        {
            shared = false;
            mapped = false;
            if (point)
            {
                EnsureCommittedMappedView();
                if (_committedMappedView != null)
                {
                    lock_fs.EnterReadLock();
                    mapped = _committedMappedView != null && _rollbackCache.Count == 0 &&
                        !TransactionalCommitIsStarted;
                    return;
                }
            }
            if (countHint < SharedReadBufferSize && Monitor.TryEnter(_sharedReadLane))
            {
                shared = true;
                CommittedReadDiagnostics.SharedRead();
                return;
            }
            CommittedReadDiagnostics.ContendedRead();
            lock_fs.EnterReadLock();
        }

        internal void ExitRecordRead(bool shared)
        {
            if (shared)
                Monitor.Exit(_sharedReadLane);
            else
                lock_fs.ExitReadLock();
        }

        internal byte[] ReadCommittedValue(DBreeze.LianaTrie.LTrieRow row, bool point, bool full, uint start, uint length)
        {
            if (point && full && TryPointValue(row, out byte[] direct))
                return direct;
            int hint = row.ValueFullLength <= Int32.MaxValue
                ? (int)(full ? row.ValueFullLength : Math.Min(length, row.ValueFullLength)) : 111;
            EnterRecordRead(point, hint, out bool shared, out bool mapped);
            try
            {
                row.EnsureStorageIncarnation(StorageFixTime);
                if (CommittedValueRead.NeedsRefresh(row, CommittedReadEpoch))
                    CommittedValueRead.Refresh(row, new CommittedRecordRead(this, shared, mapped, CommittedReadEpoch));
                if (!CommittedValueRead.Range(row, full, start, length, out long offset, out int count, out byte[] completed))
                    return completed;
                long record = row.PreferCommittedPointRead ? -1 :
                    checked((long)row.RecordPointer.DynamicLength_To_UInt64_BigEndian());
                return ReadRecord(offset, count, shared, mapped, record);
            }
            finally { ExitRecordRead(shared); }
        }

        internal byte[] ReadRecord(long offset, int count, bool shared, bool mapped, long recordOffset)
        {
            if (mapped && offset >= 0 && count >= 0)
            {
                int length = GetReadLength(offset, count, eofData);
                if (offset <= _committedMappedLength - length)
                {
                    if (length == 0)
                        return Array.Empty<byte>();
                    byte[] result = GC.AllocateUninitializedArray<byte>(length);
                    ReadCommittedMappedCore(offset, result);
                    return result;
                }
            }
            // A long key/eager value can outgrow the initial small probe. The
            // shared gate still excludes writers, but its 8 KiB window cannot
            // serve that expanded request.
            return Table_ReadCore(true, offset, count, shared && count < SharedReadBufferSize,
                !shared && count < SharedReadBufferSize, recordOffset >= 0, recordOffset,
                lockAlreadyHeld: true);
        }

        internal bool TryReadRecordInto(long offset, scoped Span<byte> destination, bool shared, bool mapped)
        {
            if (offset < 0 || offset > eofData - destination.Length ||
                _rollbackCache.Count != 0 || TransactionalCommitIsStarted)
                return false;
            if (mapped && offset <= _committedMappedLength - destination.Length)
                ReadCommittedMappedCore(offset, destination);
            else if (shared)
                ReadFromSharedBuffer(offset, destination, eofData, false, 0);
            else if (!TryReadContendedWindow(offset, destination, eofData, false, 0))
                ReadExactlyAt(_fsData, destination, offset);
            return true;
        }

        private byte[] Table_Read(bool useCache, long offset, int count,
            bool recordContinuation, long recordOffset)
        {
            // The historical FSR used one buffered FileStream cursor guarded by a table-wide
            // monitor. Keep that locality and admission behavior for small committed reads while
            // retaining positioned IO for writes, large reads, and reads of different tables.
            if (useCache && count > 0 && count < SharedReadBufferSize)
            {
                if (Monitor.TryEnter(_sharedReadLane))
                {
                    CommittedReadDiagnostics.SharedRead();
                    try
                    {
                        return Table_ReadCore(useCache, offset, count,
                            useSharedReadLane: true, useContendedReadWindow: false,
                            recordContinuation, recordOffset);
                    }
                    finally
                    {
                        Monitor.Exit(_sharedReadLane);
                    }
                }

                CommittedReadDiagnostics.ContendedRead();
                return Table_ReadCore(useCache, offset, count,
                    useSharedReadLane: false, useContendedReadWindow: true,
                    recordContinuation, recordOffset);
            }

            return Table_ReadCore(useCache, offset, count,
                useSharedReadLane: false, useContendedReadWindow: false,
                recordContinuation, recordOffset);
        }

        private byte[] Table_ReadCore(bool useCache, long offset, int count,
            bool useSharedReadLane, bool useContendedReadWindow,
            bool recordContinuation, long recordOffset, bool lockAlreadyHeld = false)
        {
            // Small committed reads already own _sharedReadLane. Writers take the same gate before
            // their write lock, so a second per-read ReaderWriterLockSlim acquisition is redundant.
            using (useSharedReadLane || lockAlreadyHeld ? default : AcquireReadLock())
            {
                if (offset < 0)
                    throw new ArgumentOutOfRangeException(nameof(offset));
                if (count < 0)
                    throw new ArgumentOutOfRangeException(nameof(count));

                long dataLength = _physicalDataLength;
                if (!useCache)
                {
                    int resultLength = GetReadLength(offset, count, dataLength + _seqBuf.EOF);
                    if (resultLength == 0)
                        return Array.Empty<byte>();

                    byte[] result = GC.AllocateUninitializedArray<byte>(resultLength);
                    if (offset < dataLength)
                    {
                        int diskPart = (int)Math.Min((long)resultLength, dataLength - offset);
                        bool readFromPage = diskPart == resultLength &&
                            TryReadCommittedPage(offset, result, dataLength);
                        if (!readFromPage)
                            ReadExactlyAt(_fsData, result, 0, diskPart, offset);
                        if (diskPart < resultLength)
                            Buffer.BlockCopy(_seqBuf.RawBuffer, 0, result, diskPart, resultLength - diskPart);
                    }
                    else
                    {
                        Buffer.BlockCopy(_seqBuf.RawBuffer, checked((int)(offset - dataLength)), result, 0, result.Length);
                    }

                    OverlayRandomBuffer(offset, result);

                    return result;
                }

                // Physical length can already include an uncommitted append; eofData remains the
                // committed visibility boundary until the transaction is finished.
                long visibleLength = offset > eofData && TransactionalCommitIsStarted ? dataLength : eofData;
                int committedLength = GetReadLength(offset, count, visibleLength);
                if (committedLength == 0)
                    return Array.Empty<byte>();

                byte[] committed = GC.AllocateUninitializedArray<byte>(committedLength);
                bool canUseCommittedCache = _rollbackCache.Count == 0 && !TransactionalCommitIsStarted;
                if (useSharedReadLane)
                {
                    ReadFromSharedBuffer(offset, committed, visibleLength,
                        recordContinuation, recordOffset);
                    if (canUseCommittedCache)
                        return committed;
                }
                else if (canUseCommittedCache &&
                    (useContendedReadWindow
                        ? TryReadContendedWindow(offset, committed, visibleLength,
                            recordContinuation, recordOffset)
                        : TryReadCommittedPage(offset, committed, visibleLength)))
                {
                    return committed;
                }
                else
                {
                    ReadExactlyAt(_fsData, committed, 0, committed.Length, offset);
                }

                if (_rollbackCache.Count != 0)
                {
                    long end = offset + committed.Length;
                    _rollbackCache.Seek(offset, out int page, out int slot);
                    while (_rollbackCache.Next(ref page, ref slot, out var rollback) && rollback.Offset < end)
                    {
                        long start = Math.Max(offset, rollback.Offset);
                        int length = (int)(Math.Min(end, rollback.End) - start);
                        ReadExactlyAt(_fsRollback, committed, (int)(start - offset), length,
                            rollback.JournalOffset + (start - rollback.Offset));
                    }
                }

                return committed;
            }
        }

        private void ReadFromSharedBuffer(long offset, Span<byte> result, long visibleLength,
            bool recordContinuation, long recordOffset)
        {
            long relativeOffset = offset - _sharedReadBufferOffset;
            bool cacheHit = _sharedReadBuffer != null &&
                _sharedReadBufferMutationVersion == _mutationVersion &&
                relativeOffset >= 0 &&
                relativeOffset <= _sharedReadBufferLength &&
                result.Length <= _sharedReadBufferLength - relativeOffset;

            if (cacheHit)
                CommittedReadDiagnostics.WindowHit();

            if (!cacheHit)
            {
                _sharedReadBuffer ??= GC.AllocateUninitializedArray<byte>(SharedReadBufferSize);
                long previousBufferOffset = _sharedReadBufferOffset;
                long previousBufferEnd = _sharedReadBufferOffset + _sharedReadBufferLength;
                bool hasCurrentWindow = _sharedReadBufferMutationVersion == _mutationVersion &&
                    _sharedReadBufferLength != 0;
                long requestEnd = checked(offset + result.Length);
                bool continuesBackwardRead = hasCurrentWindow &&
                    offset < previousBufferOffset &&
                    previousBufferOffset - offset <= SharedReadBufferSize;
                // A compact record probe in a reverse window is intentionally placed at the
                // right edge. The following key/value read starts inside that probe but can extend
                // past the edge. Keep the reverse direction while moving the window just enough
                // to contain that tail; otherwise every row alternates reverse and forward fills.
                bool continuesBackwardTail = hasCurrentWindow && _sharedReadBufferIsBackward &&
                    recordContinuation && recordOffset >= previousBufferOffset &&
                    recordOffset < previousBufferEnd && offset >= recordOffset &&
                    offset >= previousBufferOffset && offset < previousBufferEnd &&
                    requestEnd > previousBufferEnd && requestEnd - previousBufferEnd <= SharedReadBufferSize;
                bool continuesBackward = continuesBackwardRead || continuesBackwardTail;
                bool continuesForwardRead = !continuesBackward && hasCurrentWindow &&
                    offset >= previousBufferEnd - result.Length &&
                    offset <= previousBufferEnd + SharedReadBufferSize;
                // After a full window and another adjacent request in the same
                // direction, amortize the file read over a larger span. Keep
                // the small allocation on short reads and scattered probes.
                int window = SharedReadBufferSize;
                if (_allowScanMapping && (continuesBackward || continuesForwardRead) &&
                    continuesBackward == _sharedReadBufferIsBackward &&
                    _sharedReadBufferLength >= SharedReadBufferSize &&
                    visibleLength >= ReadPageSize * 2 && _rollbackCache.Count == 0 && !TransactionalCommitIsStarted)
                {
                    window = ReadPageSize;
                    if (_sharedReadBuffer.Length < window)
                        _sharedReadBuffer = GC.AllocateUninitializedArray<byte>(window);
                }
                int readAheadLength = continuesBackward || continuesForwardRead
                    ? window
                    : Math.Max(result.Length, SingleReaderReadAheadSize);
                long bufferOffset = continuesBackwardTail
                    ? Math.Max(0, requestEnd - window)
                    : continuesBackwardRead
                        ? Math.Max(0, offset - (window - result.Length))
                        : offset;
                int bufferLength = (int)Math.Min(readAheadLength, visibleLength - bufferOffset);
                bool tail = recordContinuation && recordOffset >= previousBufferOffset && recordOffset < previousBufferEnd;
                // A failed refill must not publish the previous window over a new buffer.
                _sharedReadBufferLength = 0;
                int filled = hasCurrentWindow
                    ? FillScatteredWindow(bufferOffset, bufferLength, result.Length,
                        continuesBackward || (continuesForwardRead && !tail), tail)
                    : 0;
                if (filled != 0)
                    bufferLength = filled;
                else
                    ReadExactlySequential(_fsData, _sharedReadBuffer, 0, bufferLength, bufferOffset);
                _sharedReadBufferOffset = bufferOffset;
                _sharedReadBufferLength = bufferLength;
                _sharedReadBufferMutationVersion = _mutationVersion;
                _sharedReadBufferIsBackward = continuesBackward;
                relativeOffset = offset - bufferOffset;
            }
            new ReadOnlySpan<byte>(_sharedReadBuffer, (int)relativeOffset, result.Length).CopyTo(result);
        }

        // Called only on a shared-window miss. The shared lane excludes writers
        // and view disposal. The hint contains no data or references to a reader.
        private int FillScatteredWindow(long offset, int available, int requested, bool nearby, bool tail)
        {
            if (!_allowScanMapping || _rollbackCache.Count != 0 || TransactionalCommitIsStarted)
                return 0;

            // Prefer the normal 8 KiB window for adjacent records in either
            // direction. A continuation of the current record is not a new jump.
            if (nearby)
            {
                _scatterScore = Math.Max(0, _scatterScore - 4);
                return 0;
            }

            // Require at least eight reversals between distant windows.
            // A monotone run of large records cannot trigger a mapping.
            const int threshold = 16;
            if (!tail)
            {
                bool backwards = offset < _sharedReadBufferOffset;
                _scatterScore = backwards != _lastJumpBackwards
                    ? Math.Min(threshold + 12, _scatterScore + 2)
                    : Math.Max(0, _scatterScore - 1);
                _lastJumpBackwards = backwards;
            }
            if (_scatterScore < threshold)
                return 0;

            // The outer writer gate is reentrant. Use the same view, budget
            // and fallback policy as point reads. A compact window often
            // covers both the header probe and the following value read.
            EnsureCommittedMappedView();
            int count = Math.Min(available, Math.Max(requested, 320));
            if (_committedMappedView == null || offset > _committedMappedLength - count)
                return 0;
            ReadCommittedMappedCore(offset, _sharedReadBuffer.AsSpan(0, count));
            return count;
        }

        private bool TryReadCommittedPage(long offset, Span<byte> result, long visibleLength)
        {
            int offsetInPage = (int)(offset & (ReadPageSize - 1));
            int count = result.Length;
            if (count > ReadPageSize - offsetInPage)
                return false;

            long pageOffset = offset - offsetInPage;
            int pageLength = (int)Math.Min(ReadPageSize, visibleLength - pageOffset);
            ReadPageCache cache = _threadReadPageCache ??= new ReadPageCache();
            long mutationVersion = _mutationVersion;

            // A hit is safe only for the same storage generation and committed page extent.
            // Rollback-backed and cross-page reads deliberately stay on the exact positioned path.
            if (cache.OwnerId != _instanceId ||
                cache.MutationVersion != mutationVersion ||
                cache.PageOffset != pageOffset ||
                cache.PageLength != pageLength)
            {
                cache.OwnerId = _instanceId;
                cache.MutationVersion = mutationVersion;
                cache.PageOffset = pageOffset;
                cache.PageLength = pageLength;
                cache.CandidateAccessCount = 1;
                cache.IsPopulated = false;
                return false;
            }

            if (!cache.IsPopulated)
            {
                // Small reads need two exact-read samples before admission. Larger reads retain
                // the previous second-access policy because a page fill amortizes much sooner.
                if (cache.CandidateAccessCount < byte.MaxValue)
                    cache.CandidateAccessCount++;
                int requiredAccessCount = count <= SmallReadThreshold ? 3 : 2;
                if (cache.CandidateAccessCount < requiredAccessCount)
                    return false;

                cache.Buffer ??= GC.AllocateUninitializedArray<byte>(ReadPageSize);
                ReadExactlyAt(_fsData, cache.Buffer, 0, pageLength, pageOffset);
                cache.IsPopulated = true;
            }

            new ReadOnlySpan<byte>(cache.Buffer, offsetInPage, count).CopyTo(result);
            return true;
        }

        private bool TryReadContendedWindow(long offset, Span<byte> result, long visibleLength,
            bool recordContinuation, long recordOffset)
        {
            ReadPageCache cache = _threadContendedReadWindow ??= new ReadPageCache();
            long mutationVersion = _mutationVersion;
            long relativeOffset = offset - cache.PageOffset;
            bool hit = cache.OwnerId == _instanceId && cache.MutationVersion == mutationVersion &&
                cache.IsPopulated && relativeOffset >= 0 &&
                relativeOffset <= cache.PageLength && result.Length <= cache.PageLength - relativeOffset;
            if (hit)
                CommittedReadDiagnostics.WindowHit();
            if (!hit)
            {
                bool hasCurrentWindow = cache.OwnerId == _instanceId &&
                    cache.MutationVersion == mutationVersion && cache.IsPopulated;
                long previousWindowEnd = cache.PageOffset + cache.PageLength;
                long requestEnd = checked(offset + result.Length);
                bool continuesBackwardRead = hasCurrentWindow &&
                    offset < cache.PageOffset && cache.PageOffset - offset <= SharedReadBufferSize;
                bool continuesBackwardTail = hasCurrentWindow && cache.IsBackward &&
                    recordContinuation && recordOffset >= cache.PageOffset &&
                    recordOffset < previousWindowEnd && offset >= recordOffset &&
                    offset >= cache.PageOffset && offset < previousWindowEnd &&
                    requestEnd > previousWindowEnd && requestEnd - previousWindowEnd <= SharedReadBufferSize;
                bool continuesBackward = continuesBackwardRead || continuesBackwardTail;
                long windowOffset = continuesBackwardTail
                    ? Math.Max(0, requestEnd - SharedReadBufferSize)
                    : continuesBackwardRead
                        ? Math.Max(0, offset - (SharedReadBufferSize - result.Length))
                        : offset;
                int windowLength = (int)Math.Min(
                    continuesBackward
                        ? SharedReadBufferSize
                        : Math.Max(result.Length, ContendedReadWindowSize),
                    visibleLength - windowOffset);
                cache.Buffer ??= GC.AllocateUninitializedArray<byte>(ContendedReadWindowSize);
                if (cache.Buffer.Length < windowLength)
                    cache.Buffer = GC.AllocateUninitializedArray<byte>(windowLength);
                ReadExactlyAt(_fsData, cache.Buffer, 0, windowLength, windowOffset);
                cache.OwnerId = _instanceId;
                cache.MutationVersion = mutationVersion;
                cache.PageOffset = windowOffset;
                cache.PageLength = windowLength;
                cache.IsPopulated = true;
                cache.IsBackward = continuesBackward;
                relativeOffset = offset - windowOffset;
            }

            new ReadOnlySpan<byte>(cache.Buffer, (int)relativeOffset, result.Length).CopyTo(result);
            return true;
        }

        private static int GetReadLength(long offset, int count, long length)
        {
            if (count == 0 || offset >= length)
                return 0;
            long available = length - offset;
            return available < count ? (int)available : count;
        }

        private void OverlayRandomBuffer(long offset, byte[] destination)
        {
            if (_randBuf.Count != 0)
                _randBuf.Overlay(offset, destination);
        }

#if false
        private byte[] Table_ReadLegacy(bool useCache, long offset, int count)
        {
            byte[] res = null;

            using (AcquireReadLock())
            {
                if (!useCache)
                {
                    //WRITER

                    //We read exactly what is already saved, without rollback.
                    //all data must be either in file or in buffer
                    //we must form resulting byte[]

                    //Buffer
                    //Finding first element which is smaller or equal then offset
                    List<long> bufKeys = new List<long>();

                    if (_randBuf.Count() > 0)
                    {
                        var qkvp = _randBuf.OrderByDescending(r => r.Key).Where(r => r.Key < offset).Take(1).Where(r => (r.Key + r.Value.Length - 1) >= offset);


                        if (qkvp.Count() > 0)
                        {
                            bufKeys.Add(qkvp.FirstOrDefault().Key);
                        }

                        foreach (var kvp in _randBuf.OrderBy(r => r.Key).Where(r => r.Key >= offset && r.Key < (offset + count)))
                        {
                            bufKeys.Add(kvp.Key);
                        }
                    }

                    //reading full byte[] from original file and putting on top keys
                    //We use full length of the file
                    if (offset + count > _fsData.Length + _seqBuf.EOF)
                        res = new byte[_fsData.Length + _seqBuf.EOF - offset];
                    else
                        res = new byte[count];

                    byte[] btWork = null;

                    if (offset < _fsData.Length)
                    {
                        //Starting reading from file
                        _fsData.Position = offset;

                        if (offset + res.Length <= _fsData.Length)
                        {
                            //must be taken completely from file
                            _fsData.Read(res, 0, res.Length);
                            //Console.WriteLine("3;{0};{1}", offset, ((res == null) ? -1 : res.Length));
                        }
                        else
                        {
                            //partly from file, partly from sequential cache
                            int v1 = Convert.ToInt32(_fsData.Length - offset);
                            _fsData.Read(res, 0, v1);
                            //Console.WriteLine("4;{0};{1}", offset, ((res == null) ? -1 : res.Length));
                            Buffer.BlockCopy(_seqBuf.RawBuffer, 0, res, v1, res.Length - v1);
                        }
                    }
                    else
                    {
                        //!!! threat if seqBuf is empty, should not happen thou

                        //completely taken from seqbuf
                        Buffer.BlockCopy(_seqBuf.RawBuffer, Convert.ToInt32(offset - _fsData.Length), res, 0, res.Length);
                    }


                    //putting on top
                    foreach (var bk in bufKeys)
                    {
                        if (offset + res.Length <= bk)
                            continue;

                        btWork = _randBuf[bk];

                        bool cut = false;
                        int start = 0;
                        int stop = btWork.Length;

                        if (bk < offset)
                        {
                            cut = true;
                            start = Convert.ToInt32(offset - bk);
                        }

                        if ((offset + count) < (bk + btWork.Length))
                        {
                            cut = true;
                            stop = Convert.ToInt32(offset + count - bk);
                        }

                        if (cut)
                        {
                            byte[] tmp = new byte[stop - start];
                            Buffer.BlockCopy(btWork, start, tmp, 0, tmp.Length);
                            btWork = tmp;
                        }

                        Buffer.BlockCopy(btWork, 0, res, (start > 0) ? 0 : Convert.ToInt32(bk - offset), btWork.Length);
                    }


                }
                else
                {
                    //READER

                    //we must use rollback file.
                    //We can read only up to commited file lengh eofData

                    List<long> bufKeys = new List<long>();

                    if (_rollbackCache.Count() > 0)
                    {
                        var qkvp = _rollbackCache.OrderByDescending(r => r.Key).Where(r => r.Key < offset).Take(1).Where(r => (r.Key + r.Value.l - 1) >= offset);


                        if (qkvp.Count() > 0)
                        {
                            bufKeys.Add(qkvp.FirstOrDefault().Key);
                        }

                        foreach (var kvp in _rollbackCache.OrderBy(r => r.Key).Where(r => r.Key >= offset && r.Key < (offset + count)))
                        {
                            bufKeys.Add(kvp.Key);
                        }
                    }

                    //reading full byte[] from original file and putting on top keys

                    /*
                         * Transaction with minimum 2 tables. T2 is inserted, reference to T2 KVP is taken, then this reference is saved into T1.
                         * Commit().
                         * Commit calls TransactionalCommit for every table sequentially. First it meets table T1, then T2.
                         * In both tables TransactionalCommit procedures are successfull.
                         * then Commit procedure for each table calls TransactionalCommitIsFinished (this proc will clear rollback refs and moves eofData for every table).
                         * First encounters T1 and only then T2.
                         * ....Somewhere here (between calling T1 and T2 TransactionalCommitIsFinished) starts a parallel thread.
                         * After T1 TransactionalCommitIsFinished our parallel thread P1 reads data from T1,
                         * and gets SelectDirect reference to T2 KVP. Then tries to read from not yet TransactionalCommitIsFinished T2.
                         * and for T2 happens: eofData < offset
                         *
                         * To avoid such specific case we use for calculation this._fsData.Length instead of eofData in case if (eofData < offset && TransactionalCommitIsStarted)
                         * 19.07.2013 10:25
                        */

                    //WAS
                    //if (offset + count > eofData)
                    //    res = new byte[eofData - offset];
                    //else
                    //    res = new byte[count];
                    ///////

                    //NOW
                    if (offset + count > eofData)
                    {
                        if (eofData < offset && TransactionalCommitIsStarted)   //NOT FINISHED multi-table COMMIT. SelectDirect case
                        {
                            //Probably not finished transaction and SelectDirect case. We return value,
                            //because at this momont all transaction table have successfully gone through TransactionalCommit() procedure.

                            if (offset + count > this._fsData.Length)
                            {
                                res = new byte[this._fsData.Length - offset];
                            }
                            else
                            {
                                res = new byte[count];
                            }
                        }
                        else
                        {
                            res = new byte[eofData - offset];
                        }
                    }
                    else
                        res = new byte[count];
                    ///////

                    _fsData.Position = offset;
                    _fsData.Read(res, 0, res.Length);
                    //Console.WriteLine("1;{0};{1}", offset, ((res == null) ? -1 : res.Length));

                    byte[] btWork = null;
                    RollbackRecord rb = null;
                    //putting on top
                    foreach (var bk in bufKeys)
                    {
                        if (offset + res.Length <= bk)
                            continue;

                        rb = _rollbackCache[bk];
                        //reading from rollback
                        btWork = new byte[rb.l];

                        _fsRollback.Position = rb.o;
                        _fsRollback.Read(btWork, 0, btWork.Length);

                        bool cut = false;
                        int start = 0;
                        int stop = btWork.Length;

                        if (bk < offset)
                        {
                            cut = true;
                            start = Convert.ToInt32(offset - bk);
                        }

                        if ((offset + count) < (bk + btWork.Length))
                        {
                            cut = true;
                            stop = Convert.ToInt32(offset + count - bk);
                        }

                        if (cut)
                        {
                            byte[] tmp = new byte[stop - start];
                            Buffer.BlockCopy(btWork, start, tmp, 0, tmp.Length);
                            btWork = tmp;
                        }

                        Buffer.BlockCopy(btWork, 0, res, (start > 0) ? 0 : Convert.ToInt32(bk - offset), btWork.Length);
                    }

                }
            }

            return res;
        }
#endif


        /// <summary>
        /// Cleans all buffers and flushes data to the disk
        /// </summary>
        public void Commit()
        {
            using (AcquireWriteLock())
            {
                FlushSequentialBuffer();
                FlushRandomBuffer();

                FlushFile(_fsData);
                DurabilityTestHooks.Hit("storage.data.flushed");

                if (_backupIsActive)
                {
                    this._configuration.Backup.Flush();
                }

                if (eofRollback != 0)
                {
                    //Finalizing rollback helper

                    eofRollback = 0;
                    byte[] marker = eofRollback.To_8_bytes_array_BigEndian();
                    WriteAt(_fsRollbackHelper, marker, 0, marker.Length, 0);
                    DurabilityTestHooks.Hit("storage.zero-marker.written");

                    FlushFile(_fsRollbackHelper);
                    DurabilityTestHooks.Hit("storage.zero-marker.flushed");

                    if (_backupIsActive)
                    {
                        this._configuration.Backup.WriteBackupElement(ulFileName, 2, 0, eofRollback.To_8_bytes_array_BigEndian());
                        this._configuration.Backup.Flush();
                    }
                }

                unchecked { CommittedReadEpoch++; }
                _rollbackCache.Clear();

                eofData = _physicalDataLength;
                TransactionalCommitIsStarted = false;
                InvalidateCommittedMappedView();

            }
        }

        /// <summary>
        /// Transactional Commit is started
        /// </summary>
        bool TransactionalCommitIsStarted = false;

        /// <summary>
        ///
        /// </summary>
        public void TransactionalCommit()
        {
            using (AcquireWriteLock())
            {
                FlushSequentialBuffer();
                FlushRandomBuffer();

                FlushFile(_fsData);
                DurabilityTestHooks.Hit("storage.data.flushed");

                TransactionalCommitIsStarted = true;
            }

            if (_backupIsActive)
            {
                this._configuration.Backup.Flush();
            }
            DurabilityTestHooks.Hit("transaction.participant-prepared");
        }

        /// <summary>
        ///
        /// </summary>
        public void TransactionalCommitIsFinished()
        {
            using (AcquireWriteLock())
            {
                if (eofRollback != 0)
                {
                    //Finalizing rollback helper

                    byte[] marker = 0L.To_8_bytes_array_BigEndian();
                    WriteAt(_fsRollbackHelper, marker, 0, marker.Length, 0);
                    DurabilityTestHooks.Hit("storage.zero-marker.written");

                    FlushFile(_fsRollbackHelper);
                    DurabilityTestHooks.Hit("storage.zero-marker.flushed");

                    if (_backupIsActive)
                    {
                        this._configuration.Backup.WriteBackupElement(ulFileName, 2, 0, marker);
                        this._configuration.Backup.Flush();
                    }
                    // If any write or flush fails, the same finish can retry it.
                    eofRollback = 0;
                }

                unchecked { CommittedReadEpoch++; }
                _rollbackCache.Clear();

                eofData = _physicalDataLength;

                TransactionalCommitIsStarted = false;
                InvalidateCommittedMappedView();
            }
        }

        /// <summary>
        ///
        /// </summary>
        public void TransactionalRollback() => Rollback();

        /// <summary>
        /// Standard and transactional rollback
        /// </summary>
        public void Rollback()
        {
            try
            {
                using (AcquireWriteLock())
                {
                    RollbackCore();
                    TransactionalCommitIsStarted = false;
                    InvalidateCommittedMappedView();
                }
            }
            catch (Exception ex)
            {
                IsOperable = false;
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.RESTORE_ROLLBACK_DATA_FAILED, this._fileName, ex);
            }


        }

        private void RollbackCore()
        {
            if (_randBuf.Count != 0)
            {
                usedBufferSize = 0;
                _randBuf.Clear();
            }

            if (_rollbackCache.Count == 0)
                return;

            int page = 0, slot = 0;
            while (_rollbackCache.Next(ref page, ref slot, out var rollback))
            {
                byte[] rollbackData = GC.AllocateUninitializedArray<byte>(rollback.Length);
                ReadExactlyAt(_fsRollback, rollbackData, 0, rollbackData.Length, rollback.JournalOffset);
                WriteDataAt(rollbackData, 0, rollbackData.Length, rollback.Offset);

                if (_backupIsActive)
                    _configuration.Backup.WriteBackupElement(ulFileName, 0, rollback.Offset, rollbackData);
            }

            FlushFile(_fsData);
            if (_backupIsActive)
                _configuration.Backup.Flush();

            eofRollback = 0;
            byte[] marker = eofRollback.To_8_bytes_array_BigEndian();
            WriteAt(_fsRollbackHelper, marker, 0, marker.Length, 0);
            FlushFile(_fsRollbackHelper);

            if (_backupIsActive)
            {
                _configuration.Backup.WriteBackupElement(ulFileName, 2, 0, marker);
                _configuration.Backup.Flush();
            }

            unchecked { CommittedReadEpoch++; }
            _rollbackCache.Clear();
        }












    }
}
