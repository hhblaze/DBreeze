using System;

namespace DBreeze
{
    public partial class DBreezeConfiguration
    {
        private readonly object _engineGate = new();
        private int _owners;
        private string _folder;
        private eStorage _storage;
        private long _bm25SortBufferSize = 40L * 1024 * 1024;

        /// <summary>
        /// Estimated bytes per BM25 sort buffer before spilling to local disk.
        /// Defaults to 40 MiB. No up-front allocation. Set before opening the engine.
        /// MEMORY and remote tables never spill to local files.
        /// </summary>
        public long BM25SortBufferSize
        {
            get => _bm25SortBufferSize;
            set
            {
                ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
                lock (_engineGate)
                {
                    if (_bm25SortBufferSize == value)
                        return;
                    EnsureUnbound(nameof(BM25SortBufferSize));
                    _bm25SortBufferSize = value;
                }
            }
        }

        /// <summary>
        /// Main database folder. Set it before engine initialization.
        /// The original spelling remains available for the lifetime of the engine.
        /// </summary>
        public string DBreezeDataFolderName
        {
            get => _folder;
            set
            {
                lock (_engineGate)
                {
                    if (String.Equals(_folder, value, StringComparison.Ordinal))
                        return;
                    EnsureUnbound(nameof(DBreezeDataFolderName));
                    _folder = value;
                }
            }
        }

        /// <summary>
        /// Default storage for the schema, journal and tables. Configure it before
        /// initializing an engine. An unchanged value can be assigned at any time.
        /// </summary>
        public eStorage Storage
        {
            get => _storage;
            set
            {
                lock (_engineGate)
                {
                    if (_storage == value)
                        return;
                    EnsureUnbound(nameof(Storage));
                    if (value == eStorage.MEMORY && !Backup.IsActive && AlternativeTablesLocations != null)
                    {
                        foreach (var rule in AlternativeTablesLocations)
                            if (!String.IsNullOrEmpty(rule.Value))
                                throw new InvalidOperationException("A MEMORY database cannot use a disk location for " + rule.Key);
                    }
                    _storage = value;
                }
            }
        }

        private void EnsureUnbound(string setting)
        {
            if (_owners != 0)
                throw new InvalidOperationException(setting + " cannot change while this configuration is in use by an engine.");
        }

        // Getters on the storage path require no locks. Serialize binding only
        // with setters and other engines starting or closing on this configuration.
        internal void AttachEngine()
        {
            lock (_engineGate)
            {
                if (_owners < 0)
                    throw new InvalidOperationException("The previous engine is still closing its backup.");
                if (_owners != 0 && Backup.IsActive)
                    throw new InvalidOperationException("An active backup requires a separate configuration for each engine.");
                checked { ++_owners; }
            }
        }

        internal void DetachEngine()
        {
            lock (_engineGate)
            {
                if (--_owners != 0)
                    return;
                // Keep setters and new owners out until the final backup flush
                // finishes. Do not hold the configuration lock across file I/O.
                _owners = -1;
            }
            try { Dispose(); }
            finally
            {
                lock (_engineGate)
                    _owners = 0;
            }
        }
    }
}
