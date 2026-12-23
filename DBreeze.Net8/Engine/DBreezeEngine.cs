/* 
  Copyright (C) 2012 dbreeze.tiesky.com / Alex Solovyov / Ivars Sudmalis.
  It's free software for those who think that it should be free.
*/

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;

using DBreeze.Transactions;
using DBreeze.Exceptions;
using DBreeze.TextSearch;
using DBreeze.Storage.RemoteInstance;

//under DBreeze main namespace we hold Schema and Engine.

namespace DBreeze
{
    /// <summary>
    /// Main DBreeze Database class.
    /// </summary>
    public class DBreezeEngine:IDisposable
    {
        #region "Version Number"
        /// <summary>
        /// DBreeze version number
        /// </summary>        
        //public static string Version = "01.061.20131120";
        //public static string Version = "01.068.20141205";
        //public static string Version = "01.072.20150522"; //Get it from assembly
        #endregion

   
        //later can be swapped on Configuration.DBreezeDataFolderName;
        internal string MainFolder = String.Empty;
        internal string WorkingDirectory;
        private bool memoryOnly;

        // Startup and rename each need one stable, ordered set of rules.
        // Capture at the operation boundary, never per lookup. The caller must
        // not mutate a Dictionary while it is being copied.
        private static readonly Dictionary<string, string> EmptyLocations = new();
        internal static Dictionary<string, string> SnapshotLocations(Dictionary<string, string> locations) =>
            locations == null ? null : locations.Count == 0 ? EmptyLocations :
            new Dictionary<string, string>(locations, locations.Comparer);

        private Dictionary<string, string> _locationSnapshot;
        internal Dictionary<string, string> TableLocations =>
            Volatile.Read(ref _locationSnapshot) ?? Volatile.Read(ref Configuration.AlternativeTablesLocations);

        internal static void ValidateLocationPattern(string pattern)
        {
            // Only empty patterns and malformed '#' segments can be invalid.
            // Avoid reparsing literals or allocating the prefix before '*' or '$'.
            if (pattern.Length == 0 || pattern.Contains('#'))
                SchemeInternal.DbUserTables.UserTablePatternIsOk(pattern);
        }

        internal void CheckDiskAlternative(string pattern)
        {
            if (memoryOnly)
                throw new InvalidOperationException("A MEMORY database cannot use a disk location for " + pattern);
        }
        internal Scheme DBreezeSchema = null;
        internal TextDeferredIndexer DeferredIndexer = null;
        internal TransactionsCoordinator _transactionsCoordinator = null;
        /// <summary>
        /// DBreeze resources represents an In-Memory dictionary synchronized with an internal DBreeze table. 
        /// Key is a string, Value any standard DBreeze.DataType (or serialized object by supplied serializer).
        /// Can be called from anywhere, even from other transactions. There is no need to add into sync table
        /// </summary>
        public DBreezeResources Resources = null;
        //internal bool DBisOperable = true;
        /// <summary>
        /// Db is not operable any more by DBisOperableReason reason 
        /// </summary>
        private int _dbIsOperable = 1;
        public bool DBisOperable
        {
            get => Volatile.Read(ref _dbIsOperable) == 1;
            internal set => Volatile.Write(ref _dbIsOperable, value ? 1 : 0);
        }
        /// <summary>
        /// Is filled with a text note who brought to DBisOperable = false
        /// </summary>
        private string _dbIsOperableReason = String.Empty;
        public string DBisOperableReason
        {
            get => Volatile.Read(ref _dbIsOperableReason);
            internal set => Volatile.Write(ref _dbIsOperableReason, value ?? String.Empty);
        }
        internal TransactionsJournal _transactionsJournal = null;
        internal TransactionTablesLocker _transactionTablesLocker = null;
        /// <summary>
        /// Whether engine is disposed
        /// </summary>
        public bool Disposed => Volatile.Read(ref disposed) == 1;
        private int disposed = 0;

        private readonly object _lifecycleLock = new object();

        /// <summary>
        /// Initialized from DBreezeRemoteEngine
        /// </summary>
        internal bool RemoteEngine = false;
        // The schema, journal and all their tables must use one server, including
        // trees reopened after eviction and files opened during journal recovery.
        internal IRemoteInstanceCommunicator RemoteTransport { get; private set; }
        /// <summary>
        /// DBreeze may execute some tasks in the background (like deffered text indexing). 
        /// External delegate can receive notifications about that.
        /// </summary>
        public Action<string, object> BackgroundTasksExternalNotifier = null;
        /// <summary>
        /// Dbreeze Configuration.
        /// For now BackupPlan is included.
        /// Later can be added special settings for each entity defined by string pattern.
        /// </summary>
        internal DBreezeConfiguration Configuration = null;
        private bool _configurationAttached;

        /// <summary>
        /// For DbreezeRemoteEngine wrapper
        /// </summary>
        internal DBreezeEngine() { }

        // Only the explicit OpenRegistered entry point requires an existing
        // schema, journal and registered disk tables. Legacy opens stay unchanged.
        private readonly bool _requireRegisteredPlacement;
        internal bool HasRegisteredPlacement { get; private set; }
        internal bool PinTableRollbackFiles { get; private set; }
        internal FileMode ExistingTableMode => _requireRegisteredPlacement ? FileMode.Open : FileMode.OpenOrCreate;

        internal DBreezeEngine(DBreezeConfiguration configuration, byte[] windowsFileSet)
        {
            ArgumentNullException.ThrowIfNull(windowsFileSet);
            _requireRegisteredPlacement = true;
            ConstructFromConfiguration(configuration, windowsFileSet);
        }

        // Called by the optional application helper during maintenance only.
        private byte[] CaptureWindowsFileSet() => CaptureWindowsFiles(1);
        private byte[] CaptureWindowsFileSetWithRollback() => CaptureWindowsFiles(2);

        private byte[] CaptureWindowsFileSetWithJournal() => CaptureWindowsFiles(3);
        private byte[] CaptureWindowsFileSetWithSystemTables() => CaptureWindowsFiles(4);

        private byte[] CaptureWindowsFiles(byte version)
        {
            lock (_lifecycleLock)
            {
                ThrowIfDisposed();
                if (!_requireRegisteredPlacement || DBreezeSchema == null)
                    throw new InvalidOperationException("Capture requires a local database opened with OpenRegistered.");
                return DBreezeSchema.CaptureWindowsFileSet(version);
            }
        }

        internal DBreezeEngine(DBreezeConfiguration configuration, bool requireRegisteredPlacement)
        {
            _requireRegisteredPlacement = requireRegisteredPlacement;
            ConstructFromConfiguration(configuration);
        }

        /// <summary>
        /// Dbreeze instantiator
        /// </summary>
        /// <param name="dbreezeConfiguration"></param>
        public DBreezeEngine(DBreezeConfiguration dbreezeConfiguration)
        {
            ConstructFromConfiguration(dbreezeConfiguration);
        }

        /// <summary>
        /// Constructing Dbreeze from dbreezeConfiguration
        /// </summary>
        /// <param name="dbreezeConfiguration"></param>
        /// <param name="windowsFileSet">Optional independent approval for a registered local database.</param>
        internal void ConstructFromConfiguration(DBreezeConfiguration dbreezeConfiguration, byte[] windowsFileSet = null)
        {
            ArgumentNullException.ThrowIfNull(dbreezeConfiguration);

            lock (_lifecycleLock)
            {
                ThrowIfDisposed();

                dbreezeConfiguration.AttachEngine();
                try
                {
                    Configuration = dbreezeConfiguration;

                    memoryOnly = Configuration.Storage == DBreezeConfiguration.eStorage.MEMORY &&
                        !Configuration.Backup.IsActive;
                    var locations = SnapshotLocations(Volatile.Read(ref Configuration.AlternativeTablesLocations));
                    ArgumentNullException.ThrowIfNull(locations, nameof(DBreezeConfiguration.AlternativeTablesLocations));
                    foreach (var rule in locations)
                    {
                        ValidateLocationPattern(rule.Key);
                        if (rule.Value != String.Empty)
                        {
                            ArgumentException.ThrowIfNullOrWhiteSpace(rule.Value, nameof(DBreezeConfiguration.AlternativeTablesLocations));
                            CheckDiskAlternative(rule.Key);
                        }
                    }

                    if (Configuration.Storage == DBreezeConfiguration.eStorage.RemoteInstance && !RemoteEngine)
                        throw new InvalidOperationException(
                            "DBreeze.DBreezeEngine: a remote instance must be initialized via DBreezeRemoteEngine.");

                    if (Configuration.Storage == DBreezeConfiguration.eStorage.RemoteInstance)
                        RemoteTransport = Configuration.RICommunicator;

                    MainFolder = Configuration.DBreezeDataFolderName;
                    _locationSnapshot = locations;
                    bool registered = false;
                    try
                    {
                        Storage.DurabilityTestHooks.Hit("engine.locations-validated");
                        registered = InitDb(windowsFileSet);
                        _configurationAttached = true;
                    }
                    finally
                    {
                        // A registered disk database keeps exactly the checked rules.
                        // Unregistered engines still use the caller's live dictionary.
                        if (!registered)
                            Volatile.Write(ref _locationSnapshot, null);
                    }
                }
                catch
                {
                    // Leave a failed lazy engine unable to release a later owner's
                    // binding on Dispose. Preserve the original startup exception.
                    try { dbreezeConfiguration.DetachEngine(); } catch { }
                    throw;
                }
            }
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="DBreezeDataFolderName"></param>
        public DBreezeEngine(string DBreezeDataFolderName)
        {
            if (String.IsNullOrWhiteSpace(DBreezeDataFolderName))
                throw new ArgumentException("A database folder must be supplied.", nameof(DBreezeDataFolderName));

            ConstructFromConfiguration(new DBreezeConfiguration
            {
                DBreezeDataFolderName = DBreezeDataFolderName
            });
        }

        /// <summary>
        /// InitDb
        /// </summary>
        private bool InitDb(byte[] windowsFileSet)
        {
            try
            {
                if (Configuration.Storage == DBreezeConfiguration.eStorage.DISK)
                {
                    try
                    {
                        // Resolve a relative disk location once, before opening the schema or journal.
                        ArgumentException.ThrowIfNullOrWhiteSpace(MainFolder);
                        WorkingDirectory = Environment.CurrentDirectory;
                        if (!Path.IsPathFullyQualified(MainFolder))
                            MainFolder = Path.GetFullPath(MainFolder, WorkingDirectory);
                        if (!_requireRegisteredPlacement)
                            Directory.CreateDirectory(MainFolder);
                    }
                    catch (Exception ex)
                    {
                        throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.CREATE_DB_FOLDER_FAILED, ex);
                    }
                }
                else if (!memoryOnly)
                {
                    // Remote clients and MEMORY with backup can also use local
                    // disk rules, including rules added after initialization.
                    WorkingDirectory = Environment.CurrentDirectory;
                }

                if (Configuration.Backup.IsActive)
                    Configuration.Backup.DBreezeFolderName = MainFolder;

                ReadOnlyMemory<byte> schemaIds = default, journalIds = default;
                if (windowsFileSet != null)
                {
                    PinTableRollbackFiles = Scheme.VerifyWindowsSchema(MainFolder, windowsFileSet,
                        out schemaIds, out journalIds);
                    Storage.DurabilityTestHooks.Hit("placement.system-files-checked");
                }
                DBreezeSchema = new Scheme(this, schemaIds);
                // Check before constructing the journal or opening any participant.
                bool registered = Configuration.Storage != DBreezeConfiguration.eStorage.MEMORY &&
                    DBreezeSchema.CheckRegisteredPlacement();
                if (_requireRegisteredPlacement && !registered)
                    throw new InvalidDataException("This application requires a registered DBreeze disk placement.");
                if (windowsFileSet != null)
                    DBreezeSchema.VerifyWindowsTables(windowsFileSet, PinTableRollbackFiles);
                string incompleteQueueMarker = _requireRegisteredPlacement
                    ? DBreezeSchema.PrepareRegisteredAuxiliaryTables() : null;
                HasRegisteredPlacement = registered;
                DBreezeSchema.CompleteSchemaOpen(registered);
                _transactionsCoordinator = new TransactionsCoordinator(this);
                _transactionsJournal = new TransactionsJournal(this, forEngine: true, journalIds, incompleteQueueMarker);
                _transactionTablesLocker = new TransactionTablesLocker();
                DeferredIndexer = new TextDeferredIndexer(this);
                Resources = new DBreezeResources(this);
                DeferredIndexer.StartDefferedIndexing();
                ThrowIfDisposed();
                return registered;
            }
            catch (Exception ex)
            {
                DBisOperableReason = "InitDb";
                DBisOperable = false;
                CleanupAfterFailedInitialization();

                if (ex is DBreezeException || (ex is ObjectDisposedException && Disposed))
                    throw;

                throw DBreezeException.Throw(
                    DBreezeException.eDBreezeExceptions.GENERAL_EXCEPTION_DB_NOT_OPERABLE,
                    DBisOperableReason,
                    ex);
            }
        }

        /// <summary>
        /// Dispose
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.CompareExchange(ref disposed, 1, 0) != 0)
                return;

            DBisOperableReason = "DBreezeEngine.Dispose";
            DBisOperable = false;

            List<Exception> errors = null;
            lock (_lifecycleLock)
            {
                CaptureDisposeException(ref errors, () => DeferredIndexer?.RequestStop());
                CaptureDisposeException(ref errors, () => _transactionsCoordinator?.StopEngine());
                CaptureDisposeException(ref errors, () => DeferredIndexer?.Dispose());
                CaptureDisposeException(ref errors, () => Resources?.Dispose());
                CaptureDisposeException(ref errors, () => DBreezeSchema?.Dispose());
                CaptureDisposeException(ref errors, () => _transactionsJournal?.Dispose());
                CaptureDisposeException(ref errors, () => _transactionTablesLocker?.Dispose());

                // Configuration owns the backup subsystem and must outlive all storages.
                if (_configurationAttached)
                {
                    _configurationAttached = false;
                    CaptureDisposeException(ref errors, Configuration.DetachEngine);
                }
            }

            DBisOperableReason = "DBreezeEngine.Dispose";

            if (errors == null)
                return;

            if (errors.Count == 1)
                ExceptionDispatchInfo.Capture(errors[0]).Throw();

            throw new AggregateException("One or more DBreeze components failed to dispose.", errors);
        }

        private static void CaptureDisposeException(ref List<Exception> errors, Action disposeAction)
        {
            try
            {
                disposeAction();
            }
            catch (Exception ex)
            {
                (errors ??= new List<Exception>()).Add(ex);
            }
        }

        private void CleanupAfterFailedInitialization()
        {
            try { DeferredIndexer?.RequestStop(); } catch { }
            try { _transactionsCoordinator?.StopEngine(); } catch { }
            try { DeferredIndexer?.Dispose(); } catch { }
            try { Resources?.Dispose(); } catch { }
            try { DBreezeSchema?.Dispose(); } catch { }
            try { _transactionsJournal?.Dispose(); } catch { }
            try { _transactionTablesLocker?.Dispose(); } catch { }

            DeferredIndexer = null;
            Resources = null;
            DBreezeSchema = null;
            _transactionsCoordinator = null;
            _transactionsJournal = null;
            _transactionTablesLocker = null;
        }

        private void ThrowIfDisposed()
        {
            if (Disposed)
                throw new ObjectDisposedException(nameof(DBreezeEngine));
        }

        internal virtual void EnsureInitialized(bool forTransaction = false)
        {
        }


        /// <summary>
        /// Returns transaction object.
        /// </summary>
        /// <returns></returns>
        public Transaction GetTransaction()
        {
            EnsureInitialized(forTransaction: true);

            if (!DBisOperable)
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.DB_IS_NOT_OPERABLE,DBisOperableReason,new Exception());

            //User receives new transaction from the engine
            return this._transactionsCoordinator.GetTransaction(0, eTransactionTablesLockTypes.SHARED);

        }

        /// <summary>
        /// Returns transaction object.
        /// </summary>
        /// <param name="tablesLockType">
        /// <para>SHARED: threads can use listed tables in parallel. Must be used together with tran.SynchronizeTables command, if necessary.</para>
        /// <para>EXCLUSIVE: if other threads use listed tables for reading or writing, current thread will be in a waiting queue.</para>
        /// </param>
        /// <param name="tables"></param>
        /// <returns>Returns transaction object</returns>
        public Transaction GetTransaction(eTransactionTablesLockTypes tablesLockType, params string[] tables)
        {
            EnsureInitialized(forTransaction: true);

            if (!DBisOperable)
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.DB_IS_NOT_OPERABLE, DBisOperableReason, new Exception());

            //User receives new transaction from the engine
            return this._transactionsCoordinator.GetTransaction(1, tablesLockType, tables);

        }

       
        /// <summary>
        /// Returns DBreeze schema object
        /// </summary>
        public Scheme Scheme
        {
            get
            {
                EnsureInitialized();
                return this.DBreezeSchema;
            }
        }

        /// <summary>
        /// Notifier about background events.
        /// </summary>
        /// <param name="noti"></param>
        /// <param name="obj"></param>
        internal void BackgroundNotify(string noti, object obj)
        {
            Action<string, object> notifier = BackgroundTasksExternalNotifier;
            if (notifier == null)
                return;

            ThreadPool.QueueUserWorkItem(
                static state =>
                {
                    try
                    {
                        state.Notifier(state.Notification, state.Payload);
                    }
                    catch
                    {
                    }
                },
                new BackgroundNotification(notifier, noti, obj),
                preferLocal: false);
        }

        private readonly struct BackgroundNotification
        {
            internal readonly Action<string, object> Notifier;
            internal readonly string Notification;
            internal readonly object Payload;

            internal BackgroundNotification(Action<string, object> notifier, string notification, object payload)
            {
                Notifier = notifier;
                Notification = notification;
                Payload = payload;
            }
        }

    }//end of class

}
