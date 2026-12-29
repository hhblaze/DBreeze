/*
  Copyright (C) 2012 dbreeze.tiesky.com / Alex Solovyov / Ivars Sudmalis.
  It's free software for those who think that it should be free.
*/

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

using System.IO;
using System.Diagnostics;
using System.Runtime.ExceptionServices;

using DBreeze.Storage;
using DBreeze.LianaTrie;
using DBreeze.Utils;

using DBreeze.Exceptions;

using DBreeze.SchemeInternal;
using System.Threading;

namespace DBreeze
{
    public class Scheme : IDisposable
    {
        internal DBreezeEngine Engine = null;

        // Protected by _sync_openTablesHolder. Closing an idle handle must not
        // change the placement of a table that this engine has already opened.
        private readonly Dictionary<string, (ulong Number, StorageRoute Route)> _bindings =
            new(StringComparer.Ordinal);

        /// <summary>
        /// Flag that closes file of the table if threads don't use it for reading or writing.
        /// </summary>
        internal bool AutoCloseOpenTables = true;

        // Only a successful internal restore proves why a registered table has no files.
        // Track the number under _sync_openTablesHolder so the state follows a rename.
        // Keep ordinary startup and on-disk schema entries unchanged.
        private HashSet<ulong> _consumedRestoreSources;

        internal const string SchemaFileName = "_DBreezeSchema";

        //For System Tables or Records we reserve "@@@@" sequence
        const string LastFileNumberKeyName = "@@@@LastFileNumber";

        FSR.SchemaSettings LTrieSettings;
        IStorage Storage = null;
        LTrie LTrie = null;

        //User files counter
        ulong LastFileNumber = 10000000;

        readonly DbReaderWriterLock _sync_openTablesHolder = new DbReaderWriterLock();
        readonly Dictionary<string, OpenTable> _openTablesHolder =
            new Dictionary<string, OpenTable>(StringComparer.Ordinal);

        const int IdleDiskTableLimit = 8;
        const int IdleDiskTableMilliseconds = 250;

        sealed class IdleDiskTable
        {
            internal OpenTable Table;
            internal long IdleAt;
            internal LinkedListNode<string> OrderNode;
        }

        enum DiskTableCloseState
        {
            Closing,
            Failed
        }

        sealed class DiskTableClose
        {
            internal string TableName;
            internal OpenTable Table;
            internal string Reason;
            internal DiskTableCloseState State;
            internal Exception Failure;
        }

        readonly Dictionary<string, IdleDiskTable> _idleDiskTables =
            new Dictionary<string, IdleDiskTable>(StringComparer.Ordinal);
        readonly LinkedList<string> _idleDiskTableOrder = new LinkedList<string>();
        readonly Dictionary<string, DiskTableClose> _closingDiskTables =
            new Dictionary<string, DiskTableClose>(StringComparer.Ordinal);
        Timer _idleDiskTableTimer;

        int _disposed;
        readonly object _tableUsageChanged = new object();
        long _tableUsageVersion;

        public Scheme(DBreezeEngine DBreezeEngine)
            : this(DBreezeEngine, default) { }

        internal Scheme(DBreezeEngine DBreezeEngine, ReadOnlyMemory<byte> schemaIds)
        {
            Engine = DBreezeEngine;

            this.OpenSchema(schemaIds);
            _idleDiskTableTimer = new Timer(SweepIdleDiskTables, null,
                Timeout.Infinite, Timeout.Infinite);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            Timer idleTimer = Interlocked.Exchange(ref _idleDiskTableTimer, null);
            SignalTableUsageChanged();

            if (idleTimer != null)
            {
                using (var timerDisposed = new ManualResetEvent(false))
                {
                    if (idleTimer.Dispose(timerDisposed))
                        timerDisposed.WaitOne();
                }
            }

            WaitForClosingDiskTables();

            List<Exception> errors = null;
            List<OpenTable> tablesToDispose = new List<OpenTable>();
            LTrie schemaToDispose = null;
            _sync_openTablesHolder.EnterWriteLock();
            try
            {
                foreach (var row in _openTablesHolder)
                    tablesToDispose.Add(row.Value);

                _openTablesHolder.Clear();
                _bindings.Clear();
                _consumedRestoreSources = null;
                _pinnedWindowsFiles = null;
                _idleDiskTables.Clear();
                _idleDiskTableOrder.Clear();
                foreach (DiskTableClose close in _closingDiskTables.Values)
                {
                    if (close.State == DiskTableCloseState.Failed && close.Failure != null)
                        (errors ??= new List<Exception>()).Add(close.Failure);
                }
                _closingDiskTables.Clear();
                schemaToDispose = LTrie;
                LTrie = null;
            }
            finally
            {
                _sync_openTablesHolder.ExitWriteLock();
            }

            foreach (OpenTable table in tablesToDispose)
            {
                try { table.Dispose(); }
                catch (Exception ex) { (errors ??= new List<Exception>()).Add(ex); }
            }

            if (schemaToDispose != null)
            {
                try { schemaToDispose.Dispose(); }
                catch (Exception ex) { (errors ??= new List<Exception>()).Add(ex); }
            }

            if (errors == null)
                return;

            if (errors.Count == 1)
                ExceptionDispatchInfo.Capture(errors[0]).Throw();

            throw new AggregateException("One or more DBreeze schema storages failed to dispose.", errors);
        }

        private static long IdleNow() => Stopwatch.GetTimestamp();

        private static bool IdleExpired(long now, long idleAt)
        {
            return now - idleAt >= (Stopwatch.Frequency * IdleDiskTableMilliseconds) / 1000;
        }

        private void RemoveIdleTracking(string tableName)
        {
            if (!_idleDiskTables.TryGetValue(tableName, out IdleDiskTable idle))
                return;

            _idleDiskTables.Remove(tableName);
            _idleDiskTableOrder.Remove(idle.OrderNode);
        }

        private void ScheduleIdleDiskTableSweep()
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;

            _idleDiskTableTimer?.Change(IdleDiskTableMilliseconds, Timeout.Infinite);
        }

        private void SweepIdleDiskTables(object state)
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;

            List<DiskTableClose> tablesToDispose = null;
            bool scheduleAgain = false;
            long now = IdleNow();

            _sync_openTablesHolder.EnterWriteLock();
            try
            {
                LinkedListNode<string> node = _idleDiskTableOrder.First;
                while (node != null)
                {
                    LinkedListNode<string> next = node.Next;
                    string tableName = node.Value;
                    if (!_idleDiskTables.TryGetValue(tableName, out IdleDiskTable idle))
                    {
                        _idleDiskTableOrder.Remove(node);
                        node = next;
                        continue;
                    }

                    if (idle.Table.UsageCount != 0)
                    {
                        RemoveIdleTracking(tableName);
                        node = next;
                        continue;
                    }

                    if (!IdleExpired(now, idle.IdleAt))
                    {
                        scheduleAgain = true;
                        node = next;
                        continue;
                    }

                    RemoveIdleTracking(tableName);
                    if (_openTablesHolder.TryGetValue(tableName, out OpenTable current) &&
                        ReferenceEquals(current, idle.Table) && current.UsageCount == 0)
                    {
                        BeginDiskTableClose(tableName, current, "timer", ref tablesToDispose);
                    }
                    node = next;
                }
            }
            finally
            {
                _sync_openTablesHolder.ExitWriteLock();
            }

            if (tablesToDispose != null)
                CloseDiskTables(tablesToDispose, false);

            if (scheduleAgain && Volatile.Read(ref _disposed) == 0)
                _idleDiskTableTimer?.Change(IdleDiskTableMilliseconds, Timeout.Infinite);
        }

        private void SignalTableUsageChanged()
        {
            Interlocked.Increment(ref _tableUsageVersion);
            lock (_tableUsageChanged)
                Monitor.PulseAll(_tableUsageChanged);
        }

        private void WaitForTableUsageChange(long observedVersion)
        {
            lock (_tableUsageChanged)
            {
                if (Volatile.Read(ref _tableUsageVersion) == observedVersion)
                    Monitor.Wait(_tableUsageChanged);
            }
        }

        private void WaitForClosingDiskTables()
        {
            for (;;)
            {
                long observedVersion = Volatile.Read(ref _tableUsageVersion);
                bool hasClosing = false;

                _sync_openTablesHolder.EnterReadLock();
                try
                {
                    foreach (DiskTableClose close in _closingDiskTables.Values)
                    {
                        if (close.State == DiskTableCloseState.Closing)
                        {
                            hasClosing = true;
                            break;
                        }
                    }
                }
                finally
                {
                    _sync_openTablesHolder.ExitReadLock();
                }

                if (!hasClosing)
                    return;

                WaitForTableUsageChange(observedVersion);
            }
        }

        private enum OpenTableLookup
        {
            Missing,
            Acquired,
            Closing,
            Failed
        }

        private sealed class RetryDiskTableCloseException : Exception
        {
        }

        private OpenTableLookup TryAcquireOpenTable(string tableName, out OpenTable table,
            out Exception failure)
        {
            failure = null;
            if (!_openTablesHolder.TryGetValue(tableName, out table))
                return OpenTableLookup.Missing;

            if (_closingDiskTables.TryGetValue(tableName, out DiskTableClose close) &&
                ReferenceEquals(close.Table, table))
            {
                if (close.State == DiskTableCloseState.Failed)
                {
                    failure = close.Failure;
                    return OpenTableLookup.Failed;
                }

                return OpenTableLookup.Closing;
            }

            table.Add();
            return OpenTableLookup.Acquired;
        }

        private void BeginDiskTableClose(string tableName, OpenTable table, string reason,
            ref List<DiskTableClose> tablesToDispose)
        {
            if (_closingDiskTables.ContainsKey(tableName))
                return;

            var close = new DiskTableClose
            {
                TableName = tableName,
                Table = table,
                Reason = reason,
                State = DiskTableCloseState.Closing
            };
            _closingDiskTables.Add(tableName, close);
            (tablesToDispose ??= new List<DiskTableClose>()).Add(close);
        }

        private void CloseDiskTables(List<DiskTableClose> tablesToDispose, bool throwOnFailure)
        {
            List<Exception> failures = null;
            foreach (DiskTableClose close in tablesToDispose)
            {
                Exception failure = null;
                try
                {
                    DurabilityTestHooks.Hit("scheme.idle-close.before-dispose|" + close.Reason + "|" + close.TableName);
                    close.Table.DisposeCore(reportRemoteFailure: true);
                    DurabilityTestHooks.Hit("scheme.idle-close.after-dispose|" + close.Reason + "|" + close.TableName);
                }
                catch (Exception exception)
                {
                    failure = exception;
                }

                if (failure != null)
                {
                    Engine.DBisOperableReason = "Scheme.CloseDiskTable: " + close.TableName;
                    Engine.DBisOperable = false;
                }

                _sync_openTablesHolder.EnterWriteLock();
                try
                {
                    if (!_closingDiskTables.TryGetValue(close.TableName, out DiskTableClose currentClose) ||
                        !ReferenceEquals(currentClose, close))
                    {
                        failure ??= new InvalidOperationException(
                            "The disk-table close tombstone disappeared before close completion.");
                    }

                    if (failure == null)
                    {
                        if (_openTablesHolder.TryGetValue(close.TableName, out OpenTable currentTable) &&
                            ReferenceEquals(currentTable, close.Table))
                        {
                            _openTablesHolder.Remove(close.TableName);
                        }
                        _closingDiskTables.Remove(close.TableName);
                    }
                    else
                    {
                        close.Failure = failure;
                        close.State = DiskTableCloseState.Failed;
                    }
                }
                finally
                {
                    _sync_openTablesHolder.ExitWriteLock();
                }

                if (failure != null)
                {
                    Engine.BackgroundNotify("SchemeIdleTableDisposeFailed", failure);
                    (failures ??= new List<Exception>()).Add(failure);
                }

                SignalTableUsageChanged();
            }

            if (!throwOnFailure || failures == null)
                return;

            if (failures.Count == 1)
                ExceptionDispatchInfo.Capture(failures[0]).Throw();

            throw new AggregateException("One or more idle DBreeze tables failed to close.", failures);
        }

        /*          TODO

         *  1. HERE we will add TableNames as RegEx with settings
         *  2. Checking Reserverd TableNames prefixes
         *  3. User TableName must start from @ut
         *  4. GetPhysicalPathToTheUserTable - File with DIrectory Settings for different tables parser (to make reside different tables in different HDDs or even network drives)
         */

        private void OpenSchema(ReadOnlyMemory<byte> schemaIds)
        {
            LTrieSettings = new FSR.SchemaSettings { InternalTable = true, ExpectedIds = schemaIds };

            Storage = new StorageLayer(Path.Combine(Engine.MainFolder, SchemaFileName), LTrieSettings, Engine, mode: Engine.ExistingTableMode);

            LTrie = new LTrie(Storage);

            LTrie.TableName = "DBreeze.Scheme";

            //Reading lastFileNumber
            ReadUserLastFileNumber();
        }


        internal void CompleteSchemaOpen(bool registered) => LTrieSettings.CompleteOpen(registered);

        private bool _placementKeyExcluded;

        internal bool CheckRegisteredPlacement()
        {
            if (_placementKeyExcluded)
                return false;

            var row = LTrie.GetKey(DiskPlacementRecord.Key, false, false);
            if (!row.Exists)
                return false;

            // The remote protocol cannot confirm the server's absolute disk
            // locations. A registered schema must not silently switch routes.
            if (Engine.Configuration.Storage == DBreezeConfiguration.eStorage.RemoteInstance)
                throw new InvalidDataException(
                    "This schema requires its registered local disk placement. Open it locally or " +
                    "verify the offline move and unregister the placement before using RemoteInstance.");

            byte[] expected = DiskPlacementRecord.Encode(Engine.MainFolder, Engine.TableLocations, Engine.WorkingDirectory);
            if (!expected.AsSpan().SequenceEqual(row.GetFullValue(false)))
                throw new InvalidDataException(
                    "The main folder or ordered table locations differ from the registered DBreeze placement. " +
                    "Restore the approved settings or explicitly register the move on the closed database.");
            return true;
        }

        // This reference stays in application settings. No on-disk schema row
        // changes, and ordinary opens never enumerate the user tables.
        // Version 1 pins the main files only. Version 2 includes their rollback
        // pairs. Version 3 includes the corresponding journal files as well.
        private const int TableFileIdsSize = 3 * FSR.WindowsFileIdSize;

        private static void WriteWindowsIds(string path, Span<byte> ids)
        {
            FSR.WriteWindowsFileId(path, ids);
            if (ids.Length == TableFileIdsSize)
            {
                FSR.WriteWindowsFileId(path + ".rol", ids[FSR.WindowsFileIdSize..]);
                FSR.WriteWindowsFileId(path + ".rhp", ids[(2 * FSR.WindowsFileIdSize)..]);
            }
        }

        // Layouts 1-3 are stable. Version 4 inserts the queue and resources
        // after the journal. Keep the table digest last in every version.
        private static int ExtraSystemBytes(int version) => version switch
        {
            3 => TableFileIdsSize,
            4 => 3 * TableFileIdsSize,
            _ => 0
        };

        // Reject another database's system files before even the schema can
        // run recovery. The exclusive file handles are checked again on open.
        internal static bool VerifyWindowsSchema(string folder, ReadOnlyMemory<byte> expected,
            out ReadOnlyMemory<byte> schemaIds, out ReadOnlyMemory<byte> journalIds)
        {
            int version = expected.IsEmpty ? 0 : expected.Span[0];
            int idBytes = version == 1 ? FSR.WindowsFileIdSize : TableFileIdsSize;
            int extra = ExtraSystemBytes(version);
            if (version is < 1 or > 4 || expected.Length != 1 + idBytes + extra + SHA256.HashSizeInBytes)
                throw new InvalidDataException("Invalid DBreeze Windows file set.");
            schemaIds = expected.Slice(1, idBytes);
            journalIds = version >= 3 ? expected.Slice(1 + idBytes, TableFileIdsSize) : default;
            Span<byte> actual = stackalloc byte[idBytes];
            WriteWindowsIds(Path.Combine(folder, SchemaFileName), actual);
            if (!actual.SequenceEqual(schemaIds.Span))
                throw new InvalidDataException("The DBreeze schema file differs from the approved Windows file set.");
            if (!journalIds.IsEmpty)
            {
                WriteWindowsIds(Path.Combine(folder, Transactions.TransactionsJournal.JournalFileName), actual);
                if (!actual.SequenceEqual(journalIds.Span))
                    throw new InvalidDataException("The DBreeze transaction journal differs from the approved Windows file set.");
            }
            if (version == 4)
            {
                var auxiliary = expected.Span.Slice(1 + 2 * TableFileIdsSize, 2 * TableFileIdsSize);
                WriteWindowsIds(Path.Combine(folder, TextSearch.TextDeferredIndexer.TableFileName), actual);
                FSR.RequireWindowsIds(auxiliary[..TableFileIdsSize], actual);
                WriteWindowsIds(Path.Combine(folder, DBreezeResources.TableFileName), actual);
                FSR.RequireWindowsIds(auxiliary[TableFileIdsSize..], actual);
            }
            return version >= 2;
        }

        internal byte[] CaptureWindowsFileSet(byte version)
        {
            int idBytes = version == 1 ? FSR.WindowsFileIdSize : TableFileIdsSize;
            int extra = ExtraSystemBytes(version);
            byte[] result = new byte[1 + idBytes + extra + SHA256.HashSizeInBytes];
            result[0] = version;
            WriteWindowsIds(Path.Combine(Engine.MainFolder, SchemaFileName), result.AsSpan(1, idBytes));
            if (extra != 0)
                WriteWindowsIds(Path.Combine(Engine.MainFolder, Transactions.TransactionsJournal.JournalFileName),
                    result.AsSpan(1 + idBytes, TableFileIdsSize));
            if (version == 4)
            {
                WriteWindowsIds(Path.Combine(Engine.MainFolder, TextSearch.TextDeferredIndexer.TableFileName),
                    result.AsSpan(1 + 2 * TableFileIdsSize, TableFileIdsSize));
                WriteWindowsIds(Path.Combine(Engine.MainFolder, DBreezeResources.TableFileName),
                    result.AsSpan(1 + 3 * TableFileIdsSize, TableFileIdsSize));
            }
            WriteWindowsTableDigest(result.AsSpan(1 + idBytes + extra), version >= 2, version == 4);
            return result;
        }

        internal void VerifyWindowsTables(byte[] expected, bool withRollback)
        {
            Span<byte> actual = stackalloc byte[SHA256.HashSizeInBytes];
            var files = new PinnedFileSet();
            if (expected[0] == 4)
                files.AuxiliaryIds = expected.AsMemory(1 + 2 * TableFileIdsSize, 2 * TableFileIdsSize);
            WriteWindowsTableDigest(actual, withRollback, expected[0] == 4, files);
            if (!actual.SequenceEqual(expected.AsSpan(^SHA256.HashSizeInBytes)))
                throw new InvalidDataException("The registered DBreeze table files differ from the approved Windows file set.");
            _pinnedWindowsFiles = files;
        }

        // Only OpenPinned retains identities. Table numbers survive same-location
        // renames. Only this engine's own file creations extend the initial set.
        private sealed class PinnedFileSet : Dictionary<ulong, byte[]>
        {
            internal ReadOnlyMemory<byte> AuxiliaryIds;
            internal byte[] BM25Ids;
        }
        private PinnedFileSet _pinnedWindowsFiles;

        private FileMode _queueMode = FileMode.OpenOrCreate;
        private FileMode _resourcesMode = FileMode.OpenOrCreate;
        private FileMode _bm25Mode = FileMode.OpenOrCreate;

        private static readonly byte[] BM25QueueKey = "@@@@BM25Indexer"u8.ToArray();

        internal bool BM25QueueExists()
        {
            if (_bm25Mode == FileMode.Open) return true;
            if (Engine.Configuration.Storage == DBreezeConfiguration.eStorage.RemoteInstance)
                return !_placementKeyExcluded && LTrie.GetKey(BM25QueueKey, false, false).Exists;
            if (Engine.Configuration.Storage != DBreezeConfiguration.eStorage.DISK) return false;
            try
            {
                _ = File.GetAttributes(Path.Combine(Engine.MainFolder, TextSearch.TextDeferredIndexer.BM25FileName));
                return true;
            }
            catch (FileNotFoundException) { return false; }
        }

        // RemoteInstance cannot test for a file without creating it. A local
        // database may later be served remotely, so both writers register it.
        internal void RegisterBM25Queue()
        {
            if (Engine.Configuration.Storage == DBreezeConfiguration.eStorage.MEMORY) return;
            _sync_openTablesHolder.EnterWriteLock();
            try
            {
                if (LTrie.GetKey(BM25QueueKey, false, false).Exists) return;
                LTrie.Add(BM25QueueKey, [1]);
                LTrie.Commit();
            }
            catch
            {
                Engine.DBisOperableReason = "BM25Indexer.Register";
                Engine.DBisOperable = false;
                throw;
            }
            finally { _sync_openTablesHolder.ExitWriteLock(); }
        }

        // A newly provisioned schema may have no auxiliary tables. Once a member of
        // a file set is present, never assemble a new set around the old files.
        // Check every set before the journal or the queue can be modified.
        // A short queue marker is recoverable only if the journal commits
        // the queue. Pass its path to recovery for this open only.
        internal string PrepareRegisteredAuxiliaryTables()
        {
            string incompleteQueueMarker = null;
            _queueMode = Mode(TextSearch.TextDeferredIndexer.TableFileName);
            _resourcesMode = Mode(DBreezeResources.TableFileName);
            _bm25Mode = Mode(TextSearch.TextDeferredIndexer.BM25FileName);
            return incompleteQueueMarker;

            FileMode Mode(string name)
            {
                string file = Path.Combine(Engine.MainFolder, name);
                long length;
                try { length = new FileInfo(file).Length; }
                catch (FileNotFoundException)
                {
                    bool pinned = _pinnedWindowsFiles != null &&
                        (name == TextSearch.TextDeferredIndexer.BM25FileName
                            ? _pinnedWindowsFiles.BM25Ids != null : !_pinnedWindowsFiles.AuxiliaryIds.IsEmpty);
                    if (pinned ||
                        Present(file + ".rol") || Present(file + ".rhp"))
                        throw;
                    return FileMode.CreateNew;
                }
                if (length < TrieSettings.DefaultRootSize)
                    throw new InvalidDataException("Incomplete DBreeze table: " + file);
                _ = new FileInfo(file + ".rol").Length;
                string marker = file + ".rhp";
                if (new FileInfo(marker).Length is > 0 and < sizeof(long))
                {
                    // Only WABI participates in a journal decision.
                    if (name != TextSearch.TextDeferredIndexer.TableFileName)
                        throw new InvalidDataException($"Incomplete DBreeze rollback marker: '{marker}'.");
                    incompleteQueueMarker = marker;
                }
                return FileMode.Open;
            }

            static bool Present(string file)
            {
                try { _ = File.GetAttributes(file); return true; }
                catch (FileNotFoundException) { return false; }
            }
        }

        internal TrieSettings AuxiliarySettings(string name, out FileMode mode)
        {
            if (name == TextSearch.TextDeferredIndexer.BM25FileName)
            {
                mode = _bm25Mode;
                if (_pinnedWindowsFiles?.BM25Ids != null)
                    return new FSR.RetainedSystemSettings { InternalTable = true, ExpectedIds = _pinnedWindowsFiles.BM25Ids };
                return new TrieSettings { InternalTable = true };
            }
            if (_pinnedWindowsFiles == null || _pinnedWindowsFiles.AuxiliaryIds.IsEmpty)
            {
                mode = name == DBreezeResources.TableFileName ? _resourcesMode : _queueMode;
                return new TrieSettings { InternalTable = true };
            }
            int offset = name switch
            {
                TextSearch.TextDeferredIndexer.TableFileName => 0,
                DBreezeResources.TableFileName => TableFileIdsSize,
                _ => throw new ArgumentOutOfRangeException(nameof(name))
            };
            mode = FileMode.Open;
            return new FSR.RetainedSystemSettings
            {
                InternalTable = true,
                ExpectedIds = _pinnedWindowsFiles.AuxiliaryIds.Slice(offset, TableFileIdsSize)
            };
        }

        private TrieSettings UserTableSettings(ulong number) =>
            _pinnedWindowsFiles != null && _pinnedWindowsFiles.TryGetValue(number, out var ids)
                ? new FSR.PinnedSettings(ids) : new TrieSettings();

        private TrieSettings NewTableSettings(StorageRoute route) =>
            _pinnedWindowsFiles != null && route.Storage == DBreezeConfiguration.eStorage.DISK
                ? new FSR.PinnedSettings(new byte[Engine.PinTableRollbackFiles ? TableFileIdsSize : FSR.WindowsFileIdSize])
                : new TrieSettings();

        private void CheckPinnedTable(StorageRoute route, ulong number)
        {
            if (_pinnedWindowsFiles == null || !_pinnedWindowsFiles.TryGetValue(number, out var expected) ||
                _consumedRestoreSources?.Contains(number) == true)
                return;

            Span<byte> actual = stackalloc byte[TableFileIdsSize];
            actual = actual[..expected.Length];
            WriteWindowsIds(route.StoragePath(number), actual);
            FSR.RequireWindowsIds(expected, actual);
        }

        private void WriteWindowsTableDigest(Span<byte> destination, bool withRollback, bool includeBM25,
            PinnedFileSet opening = null)
        {
            _sync_openTablesHolder.EnterReadLock();
            try
            {
                using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                // v4 retains its layout. Only databases with the optional
                // queue extend the digest, before the ordered user entries.
                if (includeBM25 && (_pinnedWindowsFiles?.BM25Ids != null || BM25QueueExists()))
                {
                    var queueIds = new byte[TableFileIdsSize];
                    WriteWindowsIds(Path.Combine(Engine.MainFolder, TextSearch.TextDeferredIndexer.BM25FileName), queueIds);
                    if (opening != null) opening.BM25Ids = queueIds;
                    else if (_pinnedWindowsFiles?.BM25Ids != null)
                        FSR.RequireWindowsIds(_pinnedWindowsFiles.BM25Ids, queueIds);
                    digest.AppendData("_DBreezeBM25Indexer"u8);
                    digest.AppendData(queueIds);
                }
                int idBytes = withRollback ? TableFileIdsSize : FSR.WindowsFileIdSize;
                Span<byte> fields = stackalloc byte[sizeof(int) + sizeof(ulong) + idBytes];
                // The schema trie provides stable byte order. Include the name
                // and number so even a rename of the same file needs approval.
                foreach (var row in LTrie.IterateForwardStartsWith("@ut"u8.ToArray(), true, false))
                {
                    string name = DbUserTables.NameEncoding.GetString(row.Key, 3, row.Key.Length - 3);
                    var route = ConfiguredRoute(name);
                    if (route.Storage == DBreezeConfiguration.eStorage.MEMORY)
                        continue;

                    ulong number = ReadTableFileNumber(row.GetFullValue(true));
                    BinaryPrimitives.WriteInt32LittleEndian(fields, row.Key.Length);
                    BinaryPrimitives.WriteUInt64LittleEndian(fields[sizeof(int)..], number);
                    if (_consumedRestoreSources?.Contains(number) == true)
                        throw new FileNotFoundException("Restore source already consumed.", route.StoragePath(number));
                    var ids = fields[(sizeof(int) + sizeof(ulong))..];
                    WriteWindowsIds(route.StoragePath(number), ids);
                    if (opening != null)
                        opening.Add(number, ids.ToArray());
                    else if (_pinnedWindowsFiles != null && _pinnedWindowsFiles.TryGetValue(number, out var previous))
                    {
                        // A new reference must not accidentally approve a file
                        // changed behind the engine since this session began.
                        if (ids.Length < previous.Length) CheckPinnedTable(route, number);
                        else FSR.RequireWindowsIds(previous, ids[..previous.Length]);
                    }
                    digest.AppendData(fields);
                    digest.AppendData(row.Key);
                }
                digest.GetHashAndReset(destination);
            }
            finally { _sync_openTablesHolder.ExitReadLock(); }
        }

        private void ReadUserLastFileNumber()
        {
            byte[] btKeyName = Encoding.UTF8.GetBytes(LastFileNumberKeyName);
            LTrieRow row = LTrie.GetKey(btKeyName, false, false);

            if (row.Exists)
            {
                byte[] fullValue = row.GetFullValue(true);
                LastFileNumber = fullValue.To_UInt64_BigEndian();
                // All metadata keys start with @@@@. A lone counter already
                // occupies that leaf. Don't fetch it again over RemoteInstance.
                _placementKeyExcluded = LTrie.rn.ShareCachedLeaf(btKeyName, DiskPlacementRecord.Key);
            }
        }

        private static ulong ReadTableFileNumber(byte[] schemaValue)
        {
            if (schemaValue == null || schemaValue.Length < 10)
                throw new InvalidDataException("The DBreeze schema record is truncated.");

            ushort protocol = BinaryPrimitives.ReadUInt16BigEndian(schemaValue.AsSpan(0, 2));
            if (protocol != 1)
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.SCHEME_FILE_PROTOCOL_IS_UNKNOWN);

            return BinaryPrimitives.ReadUInt64BigEndian(schemaValue.AsSpan(2, 8));
        }

        private static byte[] CreateTableSchemaValue(ulong fileNumber)
        {
            byte[] value = new byte[10];
            BinaryPrimitives.WriteUInt16BigEndian(value.AsSpan(0, 2), 1);
            BinaryPrimitives.WriteUInt64BigEndian(value.AsSpan(2, 8), fileNumber);
            return value;
        }

        /// <summary>
        /// Resolve the schema entry for recovery or deletion under the caller's lock.
        /// The number identifies the table in the archive independently of its local path.
        /// </summary>
        private bool TryGetTableFile(string userTableName, out StorageRoute route, out ulong number)
        {
            try
            {
                if (_bindings.TryGetValue(userTableName ?? String.Empty, out var bound))
                {
                    route = bound.Route;
                    number = bound.Number;
                    return true;
                }

                LTrieRow row = LTrie.GetKey(GetUserTableNameAsByte(userTableName), false, false);
                if (!row.Exists)
                {
                    route = default;
                    number = 0;
                    return false;
                }
                route = ConfiguredRoute(userTableName);
                number = ReadTableFileNumber(row.GetFullValue(true));
                return true;
            }
            catch (Exception ex) when (ex is not EncoderFallbackException)
            {
                this.Engine.DBisOperable = false;
                this.Engine.DBisOperableReason = "GetPhysicalPathToTheUserTable";
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.GENERAL_EXCEPTION_DB_NOT_OPERABLE, this.Engine.DBisOperableReason, ex);

            }
        }

        // Planning must not open storage. Opening a committed participant can
        // clear its rollback marker, even if a later name cannot be resolved.
        internal readonly struct CommittedRecoveryTable
        {
            private readonly string _name;
            private readonly string _path;
            private readonly DBreezeConfiguration.eStorage _storage;
            private readonly TrieSettings _settings;

            private readonly bool _requiredDisk;
            private readonly bool _requireFiles;
            private readonly (ulong Number, StorageRoute Route) _binding;

            // The queue is an internal file. A user table with the same name is unrelated.
            internal CommittedRecoveryTable(Scheme schema)
            {
                _name = TextSearch.TextDeferredIndexer.TableFileName;
                _path = Path.Combine(schema.Engine.MainFolder, _name);
                _storage = schema.Engine.Configuration.Storage;
                _requiredDisk = _storage == DBreezeConfiguration.eStorage.DISK;
                if (_storage == DBreezeConfiguration.eStorage.RemoteInstance)
                    _settings = new RemoteRecoverySettings { InternalTable = true };
                else
                {
                    _settings = schema.AuxiliarySettings(_name, out FileMode mode);
                    _requireFiles = mode == FileMode.Open;
                }
                _settings.RollbackRecovery = RollbackRecoveryIntent.FinalizeJournalCommitted;
            }

            internal CommittedRecoveryTable(Scheme schema, string name, char? expectedStore, string expectedFile)
            {
                _name = name;
                if (!schema.TryGetTableFile(name, out var route, out var number))
                    throw new InvalidDataException(
                        $"Committed transaction table '{name}' is missing from the DBreeze schema.");

                _binding = (number, route);
                _path = route.PathFor(number);
                _storage = route.Storage;
                // Only dbreezeClientFiles supplies file tokens without a local
                // store list. Legacy remote decisions have neither attribute.
                bool client = expectedStore == null && expectedFile != null;
                if (client && schema.Engine.Configuration.Storage != DBreezeConfiguration.eStorage.RemoteInstance)
                    throw new InvalidDataException("A remote decision requires the original remote configuration.");
                _requireFiles = _storage == DBreezeConfiguration.eStorage.DISK &&
                    (client || schema.Engine.ExistingTableMode == FileMode.Open);
                _requiredDisk = expectedStore == 'D' || (client && _storage == DBreezeConfiguration.eStorage.DISK);
                if ((_requiredDisk && _storage != DBreezeConfiguration.eStorage.DISK) ||
                    (expectedStore == 'M' && _storage != DBreezeConfiguration.eStorage.MEMORY))
                    throw new InvalidDataException(
                        $"Storage changed for committed transaction table '{name}'. Restore its original configuration.");
                // Validate every decision before checking or opening any participant.
                if (expectedFile != null)
                {
                    string actual = _storage switch
                    {
                        DBreezeConfiguration.eStorage.MEMORY => "-",
                        DBreezeConfiguration.eStorage.RemoteInstance => number.ToString(),
                        _ => client ? FSR.ClientJournalFile(_path) : FSR.JournalFile(schema.Engine.MainFolder, _path)
                    };
                    if (expectedFile != actual)
                        throw new InvalidDataException(
                            $"File location changed for committed transaction table '{name}'. Restore its original placement.");
                }
                if (_storage != DBreezeConfiguration.eStorage.MEMORY)
                {
                    _settings = _storage == DBreezeConfiguration.eStorage.RemoteInstance
                        ? new RemoteRecoverySettings() : schema.UserTableSettings(number);
                    _settings.RollbackRecovery = RollbackRecoveryIntent.FinalizeJournalCommitted;
                    route.Configure(_settings, schema.Engine.Configuration.Storage);
                }
            }

            internal bool HasNoDiskFiles()
            {
                if (_storage != DBreezeConfiguration.eStorage.DISK || FSR.HasCommittedData(_path, _settings, _requireFiles))
                    return false;

                // Only an unmarked decision can refer to an already transferred donor.
                if (_requiredDisk)
                    throw new FileNotFoundException($"Missing committed transaction table '{_name}'.", _path);
                return true;
            }

            internal void CheckRemoteFile(Scheme schema, ref bool? supportsCheck)
            {
                if (_settings is RemoteRecoverySettings remote)
                    remote.CheckFile(schema.Engine.RemoteTransport, _path, ref supportsCheck);
            }

            internal void FinalizeCommit(Scheme schema)
            {
                // A registered memory table has no durable rollback to finish.
                if (_storage == DBreezeConfiguration.eStorage.MEMORY)
                    return;

                using (var table = schema.OpenUserTree(_path, _settings, restoreSource: false,
                    mode: _requireFiles ? FileMode.Open : FileMode.OpenOrCreate))
                    table.TableName = _name;

                // Recovery is the first open of this user table. Keep the route
                // that was actually finalized, even after this handle is closed.
                // The internal text queue has no user schema binding.
                if (_settings.InternalTable)
                    return;
                schema._sync_openTablesHolder.EnterWriteLock();
                try { schema._bindings.TryAdd(_name ?? String.Empty, _binding); }
                finally { schema._sync_openTablesHolder.ExitWriteLock(); }
            }
        }

        /// <summary>
        /// Returns the path selected on first open, or the configured path for an
        /// unopened table. An explicit memory rule returns "MEMORY". Missing names return an empty string.
        /// </summary>
        public string GetTablePathFromTableName(string userTableName) => LookupTablePath(userTableName, false);

        // A missing destination has no published path. Predict it before touching
        // either participant, then recheck the actual allocation under the write lock.
        internal string GetRestoreDestinationPath(string name) => LookupTablePath(name, true);

        // A path to this engine's own table would skip donor synchronization,
        // detachment and the consumed-number check on its next access.
        internal void RequireExternalRestoreSource(string newTableFullPath)
        {
            ReadOnlySpan<char> file = Path.GetFileName(newTableFullPath.AsSpan());
            if (file.EndsWith(".rol", StringComparison.OrdinalIgnoreCase) ||
                file.EndsWith(".rhp", StringComparison.OrdinalIgnoreCase))
                file = file[..^4];
            if (file.IsEmpty || file[0] == '0' || !UInt64.TryParse(file,
                System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out ulong number))
                return;

            var source = new StorageRoute(DBreezeConfiguration.eStorage.DISK,
                Path.GetDirectoryName(newTableFullPath), false);
            _sync_openTablesHolder.EnterReadLock();
            try
            {
                if (number > LastFileNumber)
                    return;

                // Rules can change after a table was closed. Its bound route
                // still wins, even if its old directory no longer has a rule.
                foreach (var binding in _bindings)
                {
                    if (binding.Value.Number != number)
                        continue;
                    if (SameFolder(binding.Value.Route))
                        throw LocalDonor(binding.Key);
                    return;
                }

                // A number outside the main folder can only belong to an
                // unbound disk table matching an override. Seek directly to
                // the shared literal prefix without opening unrelated folders.
                var locations = Engine.TableLocations;
                byte[] prefix;
                if (!SameFolder(new StorageRoute(Engine.Configuration.Storage, Engine.MainFolder, false)))
                {
                    if (locations.Count == 0)
                        return;
                    prefix = ExternalTablePrefix(locations);
                    if (prefix == null)
                        return;
                }
                else
                    prefix = "@ut"u8.ToArray();

                foreach (var row in LTrie.IterateForwardStartsWith(prefix, true, false))
                {
                    if (ReadTableFileNumber(row.GetFullValue(true)) != number)
                        continue;
                    string name = DbUserTables.NameEncoding.GetString(row.Key, 3, row.Key.Length - 3);
                    if (locations.Count == 0 || SameFolder(ConfiguredRoute(name, locations)))
                        throw LocalDonor(name);
                    return;
                }
            }
            finally { _sync_openTablesHolder.ExitReadLock(); }

            bool SameFolder(StorageRoute route) =>
                route.Storage == DBreezeConfiguration.eStorage.DISK &&
                (source.Equals(route) || (OperatingSystem.IsWindows() &&
                    FSR.SameWindowsDirectory(source.Directory, route.Directory)));

            static ArgumentException LocalDonor(string name) => new ArgumentException(
                "The source belongs to this database. Use table name '" + name +
                "' with sourceTableBelongsToEngine: true.", "newTableFullPath");
        }

        private byte[] ExternalTablePrefix(Dictionary<string, string> locations)
        {
            // Table names cannot contain wildcards. Ignore memory rules and
            // keep only the literal part shared by every possible disk rule.
            string first = null;
            int length = 0;
            foreach (var rule in locations)
            {
                if (rule.Value == String.Empty)
                    continue;
                if (first == null)
                {
                    first = rule.Key;
                    length = first.AsSpan().IndexOfAny('*', '$', '#');
                    if (length < 0) length = first.Length;
                }
                else
                    length = first.AsSpan(0, length).CommonPrefixLength(rule.Key.AsSpan());
                if (length == 0) break;
            }
            if (first == null) return null;
            // Stop before surrogates. A shared UTF-16 prefix can end in
            // half a pair and user-provided masks may not be valid UTF-16.
            int surrogate = first.AsSpan(0, length).IndexOfAnyInRange('\uD800', '\uDFFF');
            if (surrogate >= 0) length = surrogate;
            return GetUserTableNameAsByte(first[..length]);
        }

        private string LookupTablePath(string userTableName, bool includeNextNumber)
        {
            _sync_openTablesHolder.EnterReadLock();
            try
            {
                if (_bindings.TryGetValue(userTableName ?? String.Empty, out var bound))
                    return bound.Route.PathFor(bound.Number);

                LTrieRow row = LTrie.GetKey(GetUserTableNameAsByte(userTableName), true, false);
                if (!row.Exists)
                    return includeNextNumber ? ConfiguredRoute(userTableName).StoragePath(checked(LastFileNumber + 1)) : String.Empty;
                return ConfiguredRoute(userTableName).PathFor(ReadTableFileNumber(row.GetFullValue(true)));
            }
            finally
            {
                _sync_openTablesHolder.ExitReadLock();
            }
        }

        /// <summary>
        /// Adds static prefix to all user table names, to
        /// make selection of tables for different purposes easier with StartsWith function
        /// </summary>
        /// <param name="tableName"></param>
        /// <returns></returns>
        private byte[] GetUserTableNameAsByte(string tableName)
        {
            tableName ??= String.Empty;
            byte[] result = new byte[3 + DbUserTables.NameEncoding.GetByteCount(tableName)];
            result[0] = (byte)'@';
            result[1] = (byte)'u';
            result[2] = (byte)'t';
            DbUserTables.NameEncoding.GetBytes(tableName.AsSpan(), result.AsSpan(3));
            return result;
        }

        internal string GetUserTableNameAsString(string tableName)
        {
            return "@ut" + tableName;
        }

        /// <summary>
        /// Acquires the table and registers its release with the transaction.
        /// </summary>
        internal LTrie GetTable(string userTableName, Transactions.Transaction owner, bool restoreSource = false, bool existingOnly = false, string restoreFrom = null)
        {
            string schemaKey = GetUserTableNameAsString(userTableName);
            for (;;)
            {
                if (Volatile.Read(ref _disposed) != 0)
                    throw new ObjectDisposedException(nameof(Scheme));

                long observedVersion = Volatile.Read(ref _tableUsageVersion);
                try
                {
                    LTrie table = GetTableOnce(userTableName, schemaKey, restoreSource, existingOnly, restoreFrom);
                    if (table != null)
                    {
                        DurabilityTestHooks.Hit("scheme.open.before-register");
                        owner.AddOpenTable(schemaKey);
                    }
                    return table;
                }
                catch (RetryDiskTableCloseException)
                {
                    WaitForTableUsageChange(observedVersion);
                }
            }
        }

        private LTrie GetTableOnce(string userTableName, string tableName, bool restoreSource, bool existingOnly, string restoreFrom)
        {

            //TODO pattern based mapping If table doesn't exist we create it with properties which could be supplied after db init as regex theme.



            //Schema protocol: 2 bytes - protocol version, other data
            //For protocol 1: first 8 bytes will be TheFileName, starting from db10000-dbN (0-N ulong). up to 10000 are reserved for dbreeze.

            //Table names are UTF-8 based, no limits

            ulong fileName = 0;
            OpenTable otl = null;

            // The overwhelmingly common path must allow concurrent readers. ReaderWriterLockSlim
            // permits only one upgradeable reader, which previously serialized every table lookup.
            _sync_openTablesHolder.EnterReadLock();
            try
            {
                OpenTableLookup lookup = TryAcquireOpenTable(tableName, out otl, out Exception closeFailure);
                if (lookup == OpenTableLookup.Acquired)
                    return otl.Trie;
                if (lookup == OpenTableLookup.Closing)
                    throw new RetryDiskTableCloseException();
                if (lookup == OpenTableLookup.Failed)
                {
                    throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.DB_IS_NOT_OPERABLE,
                        "Closing table " + tableName + " failed.", closeFailure);
                }

                // A miss must stay read-only. Avoid serializing ordinary negative lookups.
                if (existingOnly && !LTrie.GetKey(GetUserTableNameAsByte(userTableName), true, true).Exists)
                    return null;
            }
            finally
            {
                _sync_openTablesHolder.ExitReadLock();
            }

            DurabilityTestHooks.Hit("scheme.open.before-recheck");
            // Keep the legacy slow path for creation, including its write-lock recheck.
            _sync_openTablesHolder.EnterUpgradeableReadLock();
            try
            {

                OpenTableLookup lookup = TryAcquireOpenTable(tableName, out otl, out Exception closeFailure);
                if (lookup == OpenTableLookup.Acquired)
                    return otl.Trie;
                if (lookup == OpenTableLookup.Closing)
                    throw new RetryDiskTableCloseException();
                if (lookup == OpenTableLookup.Failed)
                {
                    throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.DB_IS_NOT_OPERABLE,
                        "Closing table " + tableName + " failed.", closeFailure);
                }


                //Probably table Exists in db but not in openTablesHolder

                _sync_openTablesHolder.EnterWriteLock();
                try
                {
                    //UpgradeableRead recheck
                    lookup = TryAcquireOpenTable(tableName, out otl, out closeFailure);
                    if (lookup == OpenTableLookup.Acquired)
                        return otl.Trie;
                    if (lookup == OpenTableLookup.Closing)
                        throw new RetryDiskTableCloseException();
                    if (lookup == OpenTableLookup.Failed)
                    {
                        throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.DB_IS_NOT_OPERABLE,
                            "Closing table " + tableName + " failed.", closeFailure);
                    }



                    string key = userTableName ?? String.Empty;
                    bool known = _bindings.TryGetValue(key, out var bound);
                    byte[] newTableKey = null;
                    bool consumed = false;
                    StorageRoute route;
                    if (known)
                    {
                        fileName = bound.Number;
                        route = bound.Route;
                        // A read must not turn a consumed donor into a valid empty
                        // source for a second restore. A writer may reuse the number.
                        consumed = _consumedRestoreSources?.Contains(fileName) == true;
                        if (existingOnly && consumed)
                            return null;
                    }
                    else
                    {
                        byte[] btTableName = GetUserTableNameAsByte(userTableName);
                        LTrieRow row = LTrie.GetKey(btTableName, false, false);
                        bool tableExists = row.Exists;
                        if (!tableExists)
                        {
                            // A reader must not republish a name removed during lock promotion.
                            if (existingOnly)
                                return null;
                            DbUserTables.UserTableNameIsOk(userTableName);
                            Engine.DeferredIndexer?.RequireIdle(userTableName);
                            if (restoreSource)
                                throw new FileNotFoundException("Source table is not registered: " + userTableName);
                        }

                        // Validate the selected rule before allocating a number or publishing the name.
                        route = ConfiguredRoute(userTableName);
                        if (tableExists)
                            fileName = ReadTableFileNumber(row.GetFullValue(false));
                        else
                        {
                            LTrieRootNode.ValidateKeyLength(btTableName);
                            newTableKey = btTableName;
                        }
                    }

                    if (restoreFrom != null && newTableKey != null)
                    {
                        // Other table creations may have advanced the counter during validation.
                        // Reject a conflict before creating directories, reserving or resetting files.
                        _ = new FSR.RestoreFiles(restoreFrom, route.StoragePath(checked(LastFileNumber + 1)));
                    }

                    TrieSettings ts = newTableKey == null ? UserTableSettings(fileName) : NewTableSettings(route);
                    route.Configure(ts, Engine.Configuration.Storage);
                    // A registered name can outlive a detached volume. Opening it
                    // must not create a replacement directory or any of its files.
                    FileMode mode = FileMode.OpenOrCreate;
                    if (route.Storage == DBreezeConfiguration.eStorage.DISK)
                    {
                        if (newTableKey == null)
                            mode = Engine.ExistingTableMode;
                        if (route.Alternative && mode == FileMode.OpenOrCreate && !restoreSource)
                            Directory.CreateDirectory(route.Directory);
                        if (consumed)
                        {
                            // The schema still owns this name, but Restore moved its files.
                            // Another database may since have allocated the same number.
                            string path = route.StoragePath(fileName);
                            if (restoreSource)
                                throw new FileNotFoundException("Restore source already consumed.", path);
                            if (HasTableFiles(path))
                                throw new IOException("Files already exist for a consumed restore source: " + path);
                            mode = FileMode.CreateNew;
                        }
                    }

                    LTrie trie = newTableKey == null
                        ? OpenUserTree(route.StoragePath(fileName), ts, restoreSource, mode)
                        : CreateUserTree(newTableKey, route, ts, out fileName);
                    trie.TableName = userTableName;

                    _openTablesHolder.Add(tableName, new OpenTable(trie));
                    if (!known)
                        _bindings.Add(key, (fileName, route));
                    else if (!existingOnly)
                        _consumedRestoreSources?.Remove(fileName);

                    return trie;
                }
                finally
                {
                    _sync_openTablesHolder.ExitWriteLock();
                }
            }
            catch (RetryDiskTableCloseException)
            {
                throw;
            }
            catch (Exception error) when ((restoreSource && error is FileNotFoundException or InvalidDataException)
                || (restoreFrom != null && error is ArgumentException { ParamName: "newTableFullPath" }))
            {
                throw;
            }
            catch (Exception ex)
            {
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.SCHEME_GET_TABLE_WRITE_FAILED, tableName, ex);
            }
            finally
            {
                _sync_openTablesHolder.ExitUpgradeableReadLock();
            }
        }

        private LTrie OpenUserTree(string path, TrieSettings settings, bool restoreSource, FileMode mode = FileMode.OpenOrCreate)
        {
            var storage = new StorageLayer(path, settings, Engine, restoreSource, userTable: !settings.InternalTable, mode: mode);
            try
            {
                return new LTrie(storage);
            }
            catch
            {
                // Storage opened, but the root could not be read. No owner will dispose it.
                try { storage.Table_Dispose(); }
                catch { }
                throw;
            }
        }

        private static bool HasTableFiles(string path) =>
            Path.Exists(path) || Path.Exists(path + ".rol") || Path.Exists(path + ".rhp");

        // Called only for a new name, under the schema write lock. A number can
        // outlive a failed open, but no reader may see a name without a root.
        private LTrie CreateUserTree(byte[] key, StorageRoute route, TrieSettings settings, out ulong number)
        {
            bool remote = route.Storage == DBreezeConfiguration.eStorage.RemoteInstance;
            if (remote)
                DBreeze.Storage.RemoteInstance.RemoteInstanceCommander.ValidateCommunicator(Engine.RemoteTransport);

            number = checked(LastFileNumber + 1);
            string path = route.StoragePath(number);
            bool disk = route.Storage == DBreezeConfiguration.eStorage.DISK;
            // Another schema can allocate the same number in a shared folder.
            // Report a conflict before creating even a missing member of the set.
            if (disk && HasTableFiles(path))
            {
                CommitTableDefinition(number, null, writeNumber: true);
                throw new IOException("Cannot create a table because its file number is already in use: " + path);
            }

            // MSR does not write table data to the physical backup. A standalone
            // reset for its number would delete a file without restoring any data.
            bool backupReset = route.Storage != DBreezeConfiguration.eStorage.MEMORY
                && Engine.Configuration.Backup.IsActive;

            // Reserve before a remote Open or a backup reset. On disk, emit the
            // reset only after acquiring all three new files, before writing the root.
            bool reserve = remote || backupReset;
            if (reserve)
            {
                CommitTableDefinition(number, null, writeNumber: true);
                if (backupReset && !disk)
                    RecordBackupReset(number);
            }

            DurabilityTestHooks.Hit("scheme.create.before-new-files");
            LTrie tree = OpenUserTree(path, settings, restoreSource: false, mode: disk ? FileMode.CreateNew : FileMode.OpenOrCreate);
            bool tracked = false;
            try
            {
                // CreateNew has filled the IDs from the exclusive handles. Track
                // them under the schema lock before publishing the name.
                if (settings is FSR.PinnedSettings pin)
                {
                    _pinnedWindowsFiles.Add(number, pin.Ids);
                    tracked = true;
                }
                CommitTableDefinition(number, key, writeNumber: !reserve);
                return tree;
            }
            catch
            {
                if (tracked)
                    _pinnedWindowsFiles.Remove(number);
                tree.Dispose();
                throw;
            }
        }

        private void CommitTableDefinition(ulong number, byte[] key, bool writeNumber)
        {
            try
            {
                if (writeNumber)
                    LTrie.Add(Encoding.UTF8.GetBytes(LastFileNumberKeyName), number.To_8_bytes_array_BigEndian());
                if (key != null)
                    LTrie.Add(key, CreateTableSchemaValue(number));
                LTrie.Commit();
                LastFileNumber = number;
            }
            catch
            {
                // The server may already have committed this reservation or name.
                if (Storage is StorageLayer { CommitOutcomeUnknown: true })
                {
                    Engine.DBisOperableReason = "Scheme.CreateUserTree: remote schema commit outcome unknown";
                    Engine.DBisOperable = false;
                }
                throw;
            }
        }

        /// <summary>
        /// Restore checks storage before opening or closing either participant.
        /// </summary>
        internal bool IsLocalDiskTable(string name)
        {
            _sync_openTablesHolder.EnterReadLock();
            try { return ResolveStorageRoute(name, Engine.TableLocations).Storage == DBreezeConfiguration.eStorage.DISK; }
            finally { _sync_openTablesHolder.ExitReadLock(); }
        }

        /// <summary>
        /// Called by Transaction, when it's time to be Disposed and close tables.
        /// Tables will be closed only in case of other threads don't use it.
        /// </summary>
        /// <param name="closeOpenTables"></param>
        private void KeepIdleDiskTable(string tableName, OpenTable table,
            ref List<DiskTableClose> tablesToDispose)
        {
            long now = IdleNow();
            if (_idleDiskTables.TryGetValue(tableName, out IdleDiskTable existing))
            {
                existing.Table = table;
                existing.IdleAt = now;
                _idleDiskTableOrder.Remove(existing.OrderNode);
                existing.OrderNode = _idleDiskTableOrder.AddLast(tableName);
            }
            else
            {
                _idleDiskTables.Add(tableName, new IdleDiskTable
                {
                    Table = table,
                    IdleAt = now,
                    OrderNode = _idleDiskTableOrder.AddLast(tableName)
                });
            }

            while (_idleDiskTables.Count > IdleDiskTableLimit)
            {
                string oldestName = _idleDiskTableOrder.First.Value;
                IdleDiskTable oldest = _idleDiskTables[oldestName];
                RemoveIdleTracking(oldestName);

                // A table can have been reacquired through the lock-free read path before its
                // stale idle entry was swept. Active tables are never evicted.
                if (oldest.Table.UsageCount != 0)
                    continue;

                if (_openTablesHolder.TryGetValue(oldestName, out OpenTable current) &&
                    ReferenceEquals(current, oldest.Table) && current.UsageCount == 0)
                {
                    BeginDiskTableClose(oldestName, current, "limit", ref tablesToDispose);
                }
            }
        }

        // Even a rejected rename can leave closed streams. Do not retain them in the idle cache,
        // even if the application has disabled automatic closing of ordinary tables.
        internal void CloseRestoreSource(string name, LTrie source, ulong opens, bool consumed)
        {
            string tableName = GetUserTableNameAsString(name);
            List<DiskTableClose> closing = null;
            _sync_openTablesHolder.EnterWriteLock();
            try
            {
                if (_openTablesHolder.TryGetValue(tableName, out OpenTable table) &&
                    ReferenceEquals(table.Trie, source) && table.Remove(opens))
                {
                    if (consumed)
                        (_consumedRestoreSources ??= new HashSet<ulong>()).Add(_bindings[name].Number);
                    RemoveIdleTracking(tableName);
                    BeginDiskTableClose(tableName, table, "restore", ref closing);
                }
            }
            finally
            {
                _sync_openTablesHolder.ExitWriteLock();
            }
            try
            {
                if (closing != null)
                    CloseDiskTables(closing, true);
            }
            finally
            {
                SignalTableUsageChanged();
            }
        }

        internal void CloseTables(Dictionary<string, ulong> closeOpenTables)
        {
            bool hasIdleTables = false;
            List<DiskTableClose> tablesToDispose = null;

            _sync_openTablesHolder.EnterWriteLock();
            try
            {
                foreach (var entry in closeOpenTables)
                {
                    string tableName = entry.Key;
                    if (!_openTablesHolder.TryGetValue(tableName, out OpenTable table))
                        continue;

                    // An in-memory table stays resident, but every acquisition still ends.
                    // Decide retention from the open storage, not a possibly changed mask.
                    if (table.Remove(entry.Value) && AutoCloseOpenTables &&
                        table.Trie.Storage is not StorageLayer { IsMemory: true })
                    {
                        KeepIdleDiskTable(tableName, table, ref tablesToDispose);
                        hasIdleTables = true;
                    }
                }
            }
            finally
            {
                _sync_openTablesHolder.ExitWriteLock();
            }

            try
            {
                if (tablesToDispose != null)
                    CloseDiskTables(tablesToDispose, true);
            }
            finally
            {
                if (hasIdleTables)
                    ScheduleIdleDiskTableSweep();

                SignalTableUsageChanged();
            }
        }


        // A live table can still be bound to the old route after a rule change.
        // Never clean up the new path on behalf of a different open storage.
        private static bool MatchesLocalFile(OpenTable opened, string path)
        {
            if (opened == null)
                return true;
            if (opened.Trie.Storage is not StorageLayer { IsLocalDisk: true } disk)
                return false;

            string bound = disk.Table_FileName;
            return bound == path || String.Equals(Path.GetFullPath(bound), Path.GetFullPath(path),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }

        // Called only after the name has been removed or replaced in the schema.
        // Remote tables keep their files on the server. Their restored copies
        // still need the very same reset as a local physical table.
        private void RetireTable(ulong number, StorageRoute route, OpenTable opened)
        {
            if (route.Storage == DBreezeConfiguration.eStorage.MEMORY)
                return;

            _pinnedWindowsFiles?.Remove(number);

            // Retire the name in the archive even when Restore already moved
            // the files. A later occupant of this path belongs to another table.
            bool consumed = _consumedRestoreSources?.Remove(number) == true;
            RecordBackupReset(number);
            if (consumed || route.Storage != DBreezeConfiguration.eStorage.DISK)
                return;

            string path = route.StoragePath(number);
            if (!MatchesLocalFile(opened, path))
                return;
            if (File.Exists(path))
                File.Delete(path);
            if (File.Exists(path + ".rol"))
                File.Delete(path + ".rol");
            if (File.Exists(path + ".rhp"))
                File.Delete(path + ".rhp");
        }

        private void RecordBackupReset(ulong number)
        {
            var backup = Engine.Configuration.Backup;
            if (backup.IsActive)
                backup.WriteBackupElement(number, 5, 0, null);
        }

        /// <summary>
        /// Returns if user table exists
        /// </summary>
        /// <param name="userTableName"></param>
        /// <returns></returns>
        public bool IfUserTableExists(string userTableName)
        {
            string tableName = GetUserTableNameAsString(userTableName);

            _sync_openTablesHolder.EnterReadLock();
            try
            {
                if (_openTablesHolder.ContainsKey(tableName))
                    return true;

                ////Searching on the disk
                byte[] btTableName = this.GetUserTableNameAsByte(userTableName);
                var row = LTrie.GetKey(btTableName, true, true);
                return row.Exists;
            }
            finally
            {
                _sync_openTablesHolder.ExitReadLock();
            }

            ////First trying to acquire memory storage, without lock but inside of "ignoring" try-catch, if answer is failed refer to the disk

            //_sync_openTablesHolder.EnterReadLock();
            //try
            //{
            //    if (_openTablesHolder.ContainsKey(tableName))
            //        return true;

            //}
            //finally
            //{
            //    _sync_openTablesHolder.ExitReadLock();
            //}



            //////Searching on the disk
            //byte[] btTableName = this.GetUserTableNameAsByte(userTableName);
            //var row = LTrie.GetKey(btTableName, true);
            //return row.Exists;
        }

        /// <summary>
        /// Returns List of user tables starting from specified mask.
        /// If mask is String.Empty returns all user tables
        /// </summary>
        /// <param name="mask"></param>
        /// <returns></returns>
        public List<string> GetUserTableNamesStartingWith(string mask)
        {
            List<string> ret = new List<string>();

            //No lock here, while IterateForwardStartsWith of the LTrie is safe (new root is created), and we don't acquire value from the key (which could be delete).
            //_sync_openTablesHolder.EnterReadLock();
            //try
            //{
            byte[] btKeyName = GetUserTableNameAsByte(mask);

            foreach (var row in LTrie.IterateForwardStartsWith(btKeyName, true, false))
            {
                //try       //try-catch could be necessary in case if we acquire value, which was deleted by other thread. Here we don't acquire value.
                //{
                ret.Add(Encoding.UTF8.GetString(row.Key, 3, row.Key.Length - 3));
                //}
                //catch
                //{}

            }
            //}
            //finally
            //{
            //    _sync_openTablesHolder.ExitReadLock();
            //}

            return ret;
        }


        /// <summary>
        /// Deletes a user table. If it is in use, throws DBreezeException
        /// before removing the table. Dispose its transactions before retrying.
        /// </summary>
        /// <param name="userTableName"></param>
        public void DeleteTable(string userTableName)
        {
            for (;;)
            {
                if (Volatile.Read(ref _disposed) != 0)
                    return;

                long observedVersion = Volatile.Read(ref _tableUsageVersion);
                if (DeleteTableInternal(userTableName))
                    return;

                WaitForTableUsageChange(observedVersion);
            }
        }

        // Called under the schema write lock. Detach first, so a failed
        // Close leaves the schema intact without publishing a disposed trie.
        private void CloseForSchemaChange(string name, OpenTable table)
        {
            RemoveIdleTracking(name);
            _openTablesHolder.Remove(name);
            table.DisposeCore(reportRemoteFailure: true);
        }

        // Called with the holder write lock, before closing either participant.
        private static void RequireUnused(string name, OpenTable table)
        {
            if (table != null && table.UsageCount != 0)
                throw new InvalidOperationException("Table is in use: " + name);
        }

        private bool DeleteTableInternal(string userTableName)
        {
            string tableName = GetUserTableNameAsString(userTableName);
            bool completed = false;
            _sync_openTablesHolder.EnterWriteLock();
            try
            {
                if (_closingDiskTables.TryGetValue(tableName, out DiskTableClose close))
                {
                    if (close.State == DiskTableCloseState.Failed)
                    {
                        throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.DB_IS_NOT_OPERABLE,
                            "Closing table " + tableName + " failed.", close.Failure);
                    }

                    return false;
                }

                _openTablesHolder.TryGetValue(tableName, out OpenTable openTable);
                RequireUnused(userTableName, openTable);
                Engine.DeferredIndexer?.RequireIdle(userTableName);
                if (openTable != null)
                    CloseForSchemaChange(tableName, openTable);

                if (TryGetTableFile(userTableName, out var route, out var number))
                {
                    CheckPinnedTable(route, number);
                    byte[] btTableName = GetUserTableNameAsByte(userTableName);
                    LTrie.Remove(ref btTableName);
                    LTrie.Commit();

                    _bindings.Remove(userTableName ?? String.Empty);
                    RetireTable(number, route, openTable);
                }

                completed = true;
            }
            catch (Exception ex)
            {
                throw DBreezeException.Throw(
                    DBreezeException.eDBreezeExceptions.SCHEME_TABLE_DELETE_FAILED,
                    userTableName,
                    ex);
            }
            finally
            {
                _sync_openTablesHolder.ExitWriteLock();
            }

            if (completed)
                SignalTableUsageChanged();
            return completed;
        }


        /// <summary>
        /// Renames user table, if it existed.
        /// Waits for active users of the source. Never waits for a source from
        /// inside a transaction. An active destination cannot be replaced.
        /// In either conflict, dispose the affected transactions before retrying.
        /// </summary>
        /// <param name="oldUserTableName"></param>
        /// <param name="newUserTableName"></param>
        public void RenameTable(string oldUserTableName, string newUserTableName)
        {
            if (String.Equals(oldUserTableName, newUserTableName, StringComparison.Ordinal))
                return;

            DbUserTables.UserTableNameIsOk(oldUserTableName);
            DbUserTables.UserTableNameIsOk(newUserTableName);

            for (; ; )
            {
                if (Volatile.Read(ref _disposed) != 0)
                    return;

                long observedVersion = Volatile.Read(ref _tableUsageVersion);
                // Check the coordinator outside the schema lock to avoid reversing lock order.
                bool canWait = Engine._transactionsCoordinator?.HasCurrentTransaction() != true;
                if (RenameTableInternal(oldUserTableName, newUserTableName, canWait))
                    return;

                WaitForTableUsageChange(observedVersion);
            }
        }

        /// <summary>
        /// Renames user table, if it existed.
        /// <para>If there are threads which are working with this table, rename will not be finished and will return false</para>
        /// </summary>
        /// <param name="oldUserTableName"></param>
        /// <param name="newUserTableName"></param>
        /// <returns>true if successfully renamed, otherwise false</returns>
        private bool RenameTableInternal(string oldUserTableName, string newUserTableName, bool canWait)
        {
            _sync_openTablesHolder.EnterWriteLock();
            try
            {
                string oldTableName = GetUserTableNameAsString(oldUserTableName);
                string newTableName = GetUserTableNameAsString(newUserTableName);
                byte[] btOldTableName = GetUserTableNameAsByte(oldUserTableName);
                byte[] btNewTableName = GetUserTableNameAsByte(newUserTableName);

                if (_closingDiskTables.TryGetValue(oldTableName, out DiskTableClose sourceClose))
                {
                    if (sourceClose.State == DiskTableCloseState.Failed)
                    {
                        throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.DB_IS_NOT_OPERABLE,
                            "Closing table " + oldTableName + " failed.", sourceClose.Failure);
                    }
                    return false;
                }

                if (_closingDiskTables.TryGetValue(newTableName, out DiskTableClose destinationClose))
                {
                    if (destinationClose.State == DiskTableCloseState.Failed)
                    {
                        throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.DB_IS_NOT_OPERABLE,
                            "Closing table " + newTableName + " failed.", destinationClose.Failure);
                    }
                    return false;
                }

                LTrieRow sourceRow = LTrie.GetKey(btOldTableName, false, false);
                if (!sourceRow.Exists)
                    return true;

                // Comparing routes from two different rule sets can make an
                // unsupported cross-directory rename look like a local one.
                var locations = Engine.TableLocations;
                StorageRoute oldRoute;
                if (_bindings.TryGetValue(oldUserTableName ?? String.Empty, out var bound))
                {
                    // Only the destination can depend on the rules in this case.
                    oldRoute = bound.Route;
                }
                else
                {
                    locations = DBreezeEngine.SnapshotLocations(locations);
                    oldRoute = ConfiguredRoute(oldUserTableName, locations);
                    DurabilityTestHooks.Hit("scheme.rename.source-location");
                }
                StorageRoute newRoute = ResolveStorageRoute(newUserTableName, locations);
                if (!oldRoute.Equals(newRoute))
                {
                    throw new InvalidOperationException(
                        "Renaming a table across different storage locations is not supported.");
                }

                // Check before waiting for an active indexer. A writer still
                // committing cannot release its usage under this schema lock.
                Engine.DeferredIndexer?.RequireIdle(oldUserTableName);
                Engine.DeferredIndexer?.RequireIdle(newUserTableName);
                _openTablesHolder.TryGetValue(newTableName, out OpenTable destinationOpenTable);
                RequireUnused(newUserTableName, destinationOpenTable);

                _openTablesHolder.TryGetValue(oldTableName, out OpenTable sourceOpenTable);
                if (canWait && sourceOpenTable != null && sourceOpenTable.UsageCount != 0)
                    return false;
                if (!canWait)
                    RequireUnused(oldUserTableName, sourceOpenTable);

                bool inMemory = oldRoute.Storage == DBreezeConfiguration.eStorage.MEMORY;
                if (!inMemory && sourceOpenTable != null)
                {
                    CloseForSchemaChange(oldTableName, sourceOpenTable);
                    sourceOpenTable = null;
                }

                ulong sourceFileNumber = ReadTableFileNumber(sourceRow.GetFullValue(false));

                LTrieRow destinationRow = LTrie.GetKey(btNewTableName, false, false);
                ulong? replacedNumber = destinationRow.Exists
                    ? ReadTableFileNumber(destinationRow.GetFullValue(false)) : null;

                // Restore moves the source files but keeps the schema entry.
                // Never retire a real destination in exchange for that empty name.
                bool verifySource = oldRoute.Storage == DBreezeConfiguration.eStorage.DISK &&
                    (replacedNumber.HasValue || Engine.ExistingTableMode == FileMode.Open);
                if (verifySource && _consumedRestoreSources?.Contains(sourceFileNumber) == true)
                    throw new FileNotFoundException("Restore source already consumed.", oldRoute.StoragePath(sourceFileNumber));

                CheckPinnedTable(oldRoute, sourceFileNumber);
                if (replacedNumber.HasValue)
                    CheckPinnedTable(newRoute, replacedNumber.Value);

                using var sourceFiles = verifySource
                    ? new FSR.RenameSource(oldRoute.StoragePath(sourceFileNumber), replacedNumber.HasValue)
                    : default;
                if (destinationOpenTable != null)
                {
                    CloseForSchemaChange(newTableName, destinationOpenTable);
                }

                LTrie.ChangeKey(ref btOldTableName, ref btNewTableName);
                LTrie.Commit();

                _bindings.Remove(oldUserTableName);
                _bindings[newUserTableName] = (sourceFileNumber, newRoute);

                if (inMemory && sourceOpenTable != null)
                {
                    RemoveIdleTracking(oldTableName);
                    _openTablesHolder.Remove(oldTableName);
                    sourceOpenTable.Trie.TableName = newUserTableName;
                    _openTablesHolder.Add(newTableName, sourceOpenTable);
                }

                if (replacedNumber is ulong previous && previous != sourceFileNumber)
                    RetireTable(previous, newRoute, destinationOpenTable);
            }
            catch (Exception ex)
            {
                throw DBreezeException.Throw(
                    DBreezeException.eDBreezeExceptions.SCHEME_TABLE_RENAME_FAILED,
                    oldUserTableName,
                    ex);
            }
            finally
            {
                _sync_openTablesHolder.ExitWriteLock();
            }

            return true;
        }

        private StorageRoute ResolveStorageRoute(string name, Dictionary<string, string> locations) =>
            _bindings.TryGetValue(name ?? String.Empty, out var bound) ? bound.Route : ConfiguredRoute(name, locations);

        private StorageRoute ConfiguredRoute(string name) => ConfiguredRoute(name, Engine.TableLocations);

        private StorageRoute ConfiguredRoute(string name, Dictionary<string, string> locations)
        {
            ArgumentNullException.ThrowIfNull(locations, nameof(DBreezeConfiguration.AlternativeTablesLocations));
            static bool IsWildcard(char c) => c is '*' or '$' or '#';
            bool literalStart = !String.IsNullOrEmpty(name) && !IsWildcard(name[0]);
            foreach (var pattern in locations)
            {
                // A caller can still set the public dictionary after startup.
                DBreezeEngine.ValidateLocationPattern(pattern.Key);
                // Disjoint literal prefixes cannot intersect. Either side can be a mask.
                if (literalStart && pattern.Key[0] != name[0] && !IsWildcard(pattern.Key[0]))
                    continue;
                if (!DbUserTables.PatternsIntersect(pattern.Key, name))
                    continue;

                if (pattern.Value == String.Empty)
                    return new StorageRoute(DBreezeConfiguration.eStorage.MEMORY, Engine.MainFolder, true);

                Engine.CheckDiskAlternative(pattern.Key);
                string folder = pattern.Value;
                ArgumentException.ThrowIfNullOrWhiteSpace(folder);
                if (!Path.IsPathFullyQualified(folder))
                    folder = Path.GetFullPath(folder, Engine.WorkingDirectory);
                return new StorageRoute(DBreezeConfiguration.eStorage.DISK, folder, true);
            }

            return new StorageRoute(Engine.Configuration.Storage, Engine.MainFolder, false);
        }

        private readonly struct StorageRoute : IEquatable<StorageRoute>
        {
            internal readonly DBreezeConfiguration.eStorage Storage;
            internal readonly string Directory;
            internal readonly bool Alternative;

            internal StorageRoute(DBreezeConfiguration.eStorage storage, string directory, bool alternative)
            {
                Storage = storage;
                Directory = directory;
                Alternative = alternative;
            }

            internal string StoragePath(ulong number) => Path.Combine(Directory, number.ToString());

            internal string PathFor(ulong number) =>
                Alternative && Storage == DBreezeConfiguration.eStorage.MEMORY ? "MEMORY" : StoragePath(number);

            internal void Configure(TrieSettings settings, DBreezeConfiguration.eStorage current)
            {
                if (!Alternative && Storage == current)
                    return;

                settings.StorageWasOverriden = true;
                settings.AlternativeTableStorageType = Storage;
                if (Storage == DBreezeConfiguration.eStorage.DISK)
                    settings.AlternativeTableStorageFolder = Directory;
            }

            // A rename requires equal storage, even if the same directory has two spellings.
            private string ComparableDirectory => Storage == DBreezeConfiguration.eStorage.DISK
                ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(Directory))
                : String.Empty;

            public bool Equals(StorageRoute other)
            {
                if (Storage != other.Storage)
                    return false;

                StringComparison comparison = OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal;
                return String.Equals(ComparableDirectory, other.ComparableDirectory, comparison);
            }

            public override bool Equals(object obj) => obj is StorageRoute other && Equals(other);

            public override int GetHashCode()
            {
                StringComparer comparer = OperatingSystem.IsWindows()
                    ? StringComparer.OrdinalIgnoreCase
                    : StringComparer.Ordinal;
                return HashCode.Combine(Storage, comparer.GetHashCode(ComparableDirectory));
            }
        }

        // Entry point for the optional .NET 8 TableNumbers source adapter.
        // Query registration only. Don't bind a route, open a user tree or reserve an ID.
        internal bool TryGetTableNumber(string tableName, out ulong number)
        {
            number = 0;
            ArgumentNullException.ThrowIfNull(tableName);
            DbUserTables.UserTableNameIsOk(tableName);

            _sync_openTablesHolder.EnterReadLock();
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                if (_bindings.TryGetValue(tableName, out var bound))
                {
                    number = bound.Number;
                    return true;
                }

                byte[] key = GetUserTableNameAsByte(tableName);
                LTrieRootNode.ValidateKeyLength(key);
                LTrieRow row = LTrie.GetKey(key, true, false);
                if (!row.Exists)
                    return false;

                number = ReadTableFileNumber(row.GetFullValue(true));
                return true;
            }
            finally
            {
                _sync_openTablesHolder.ExitReadLock();
            }
        }
    }
}
