# DBreeze for LLM Agents

This standalone guide covers the latest DBreeze release on **.NET 8+**. It lists **97 public `Transaction` methods** (71 core and text methods, 8 vector methods and 18 ranked-search methods) and **6 public `Scheme` methods**.

[engine initialization](#2-engine-initialization-and-lifetime) · [transaction rules](#3-transaction-lifetime-threading-and-locking) · [exact API index](#4-exact-public-transaction-api-97-methods) · [ordered bulk mutations](#55-ordered-bulk-insert-update-and-delete) · [Scheme](#6-scheme-api-6-methods) · [deep cloning](#84-deep-cloning-with-clonebyexpressiontree) · [text search](#9-text-search) · [ranked search](#91-bm25-bm25f-and-hybrid-rrf) · [vectors](#10-hnsw-vectors) · [high-load checklist](#12-high-load-checklist)

Common namespaces:

```csharp
using DBreeze;
using DBreeze.DataTypes;
using DBreeze.Utils;
using DBreeze.Transactions;
```

## 1. Runtime and API Availability

Before using optional features, check that the DBreeze assembly NuGet selects for your application exposes the required APIs, such as `Transaction.VectorsInsert` for HNSW or `CloneByExpressionTree()` for deep copying. Vector examples use C# tuple syntax.

For Windows, Linux, macOS, Android or iOS, test the published application on the intended platform with its actual trimming, AOT and storage settings. Check that the database and backup folders are writable.

DBreeze is an embedded key/value database. The first write creates the table. Keys are ordered lexicographically by their serialized bytes. One engine coordinates concurrent transactions for a database.

## 2. Engine Initialization and Lifetime

### 2.1 Minimal disk engine

Create one long-lived `DBreezeEngine` for one physical database folder. Reuse it across threads; create a separate transaction for each unit of work. Do not create multiple engines over the same folder: DBreeze opens its storage files exclusively.

```csharp
private static readonly DBreezeEngine Engine =
    new DBreezeEngine(@"D:\Data\MyApplication\DBreeze");
```

The string constructor requires a non-empty folder, creates it when needed, uses disk storage, and initializes the scheme, transaction journal, recovery, resources, and deferred text indexer. Construction is synchronous. If initialization or journal recovery fails, construction throws; do not continue with a partially initialized database.

`DBreezeEngine` is normally an application singleton (or a singleton registration in a DI container), not a per-request object. Dispose it once during orderly application shutdown:

```csharp
public static void ShutdownDatabase()
{
    Engine.Dispose();
}
```

`Dispose()` is idempotent, stops background work, closes tables/journal/resources, and disposes the configuration (including `Backup`). Keep the configuration alive while the engine is running. Use a separate configuration per engine, especially with Backup enabled.

### 2.2 Full configuration

Configure process-wide serializers and encryption before the first related read/write, then construct the engine.

```csharp
// Process-wide serializer contract. Keep it stable for the lifetime of all engines
// and across application versions that must read the same stored objects.
CustomSerializator.ByteArraySerializator = delegate(object value)
{
    return MySerializer.Serialize(value);
};
CustomSerializator.ByteArrayDeSerializator = delegate(byte[] data, Type type)
{
    return MySerializer.Deserialize(data, type);
};

var textEncryptor = new DBreeze.TextSearch.WabiStreamCrypto(aesKeyBytes, aesIvBytes);

var configuration = new DBreezeConfiguration
{
    DBreezeDataFolderName = @"D:\Data\MyApplication\DBreeze",
    Storage = DBreezeConfiguration.eStorage.DISK,
    NotifyAhead_WhenWriteTablePossibleDeadlock = true,
    Backup = new DBreeze.Storage.Backup
    {
        BackupFolderName = @"E:\Backups\MyApplication",
        IncrementalBackupFileIntervalMin = 30
    },
    TextSearchConfig = new DBreezeConfiguration.TextSearchConfiguration
    {
        QuantityOfWordsInBlock = 1000,
        MinimalBlockReservInBytes = 100000,
        MaximalWordSize = 50,
        TextEncryptor = textEncryptor,
        UseTextEncryptor = true
    },
    VectorLayerConfig = new DBreezeConfiguration.VectorlayerConfiguration
    {
        Dense = 1000
    }
};

// The first matching placement rule wins.
// Use disjoint rules so table placement does not depend on enumeration order.
configuration.AlternativeTablesLocations.Add("cache_*", String.Empty); // memory
configuration.AlternativeTablesLocations.Add("archive_*", @"F:\DBreezeArchive");

var engine = new DBreezeEngine(configuration);
```

Configuration reference:

| Setting | Default / contract |
|:--------|:-------------------|
| `DBreezeDataFolderName` | Required for DISK. Keep the exact folder path and `Storage` unchanged until shutdown. Changing either after initialization throws `InvalidOperationException`. |
| `Storage` | DISK by default. Choose MEMORY or RemoteInstance before initialization. DBreezeRemoteEngine starts on first Scheme or GetTransaction. After failed startup, reuse the configuration with a new engine. In a disk database, reapply MEMORY rules on restart. Table names persist, rows do not. |
| `AlternativeTablesLocations` | Dictionary of table patterns and destinations. The first matching entry wins. An empty destination selects MEMORY. Configure the rules before startup. |
| `Backup` | Non-null but inactive until `BackupFolderName` is successfully configured. |
| `NotifyAhead_WhenWriteTablePossibleDeadlock` | `true`; detects a likely unreserved second write table early. Keep enabled. |
| `TextSearchConfig` | Text index block sizing and optional encryptor. |
| `VectorLayerConfig.Dense` | Global density setting, clamped to 50–5000. Configure HNSW parameters per table. |
| `RICommunicator` | Required for `RemoteInstance`. Keep the same adapter attached to one database for the engine lifetime. Replacing or clearing it after initialization causes the next `GetTransaction()` to throw `DBreezeException`. |

### 2.3 Disk, memory, and mixed placement

Give each independent database its own folders. Use absolute paths and restore the same ordered placement rules on every startup, including recovery. Changing a rule can redirect an existing name to another database’s files. A nonempty alternative path selects local disk, even on a remote client.

The first successful open binds a table to its location for the engine lifetime. Recovery can perform that first open. Relative paths use the working directory at initialization. The dictionary accepts entries before the engine validates them. Avoid concurrent edits. A MEMORY engine without backup rejects disk destinations.

If opening a new disk table fails because its file number is occupied, check folder ownership and the placement rules before retrying in a new transaction. A failed open can consume a file number. If a remote commit acknowledgement is lost, check the table name and data after recovery before retrying.

Fully in-memory engine (all content disappears on disposal/process exit):

```csharp
var memoryEngine = new DBreezeEngine(new DBreezeConfiguration
{
    Storage = DBreezeConfiguration.eStorage.MEMORY
});
```

Mixed placement keeps the scheme in the main database and routes matching user tables:

```csharp
var configuration = new DBreezeConfiguration
{
    DBreezeDataFolderName = @"D:\Data\Main",
    Storage = DBreezeConfiguration.eStorage.DISK
};
configuration.AlternativeTablesLocations.Add("mem_*", String.Empty);
configuration.AlternativeTablesLocations.Add("cold_*", @"F:\Data\Cold");

var engine = new DBreezeEngine(configuration);
string path = engine.Scheme.GetTablePathFromTableName("mem_sessions");
```

A placement rule alone does not register a table. For a new name, `path` is `String.Empty`. After the first write registers `mem_sessions`, call the method again to get `"MEMORY"`.

Pattern syntax used by `AlternativeTablesLocations` and `SynchronizeTables`:

| Pattern | Meaning |
|:--------|:--------|
| `Items*` | `Items` followed by one or more arbitrary characters; the suffix after `*` is ignored. |
| `Items$` | `Items` followed by one or more non-`/` characters. |
| `Items#/Pictures` | `Items`, one or more non-`/` characters, `/Pictures`. |

Do not depend on overlapping patterns. Use exact, disjoint prefixes wherever possible.

### 2.4 Table names

Literal table names must be non-empty and may not contain DBreeze-reserved characters `*`, `#`, `$`, `@`, `\`, `^`, `~`, or `´`. `/` is allowed and is commonly used for hierarchical table names. Pattern characters belong only in synchronization/configuration patterns.

Use well-formed UTF-16 for names and listing prefixes. When shortening a name, keep surrogate pairs together. Enumerate existing names with `engine.Scheme.GetUserTableNamesStartingWith("")` and reuse the exact spelling.

### 2.5 Incremental backup and restore

Set `BackupFolderName` to enable incremental backup. Start from an empty database or keep an initial full snapshot. Retain the `dbreeze_ibp_*` files in order. Include the extra writes in your capacity and performance estimates.

A relative archive path is resolved when assigned. `StartRestoration()` resolves its input and output paths once per call. Changes in `OnRestore` apply to the next call. Overlapping calls on the same restorer throw `InvalidOperationException`.

For an offline copy, finish recovery at the original location and stop all clients. Copy the complete database, including every alternative folder, the schema, journal, resources, deferred index and `.rol` and `.rhp` files. Keep the original intact until you have verified the copy independently.

Close the engine before restoring. Use a dedicated empty folder for a full restore or the matching base copy for an incremental restore. Table numbers can overlap across databases. Keep each restore isolated from all other databases.

```csharp
engine.Dispose();

var restorer = new DBreeze.Storage.BackupRestorer
{
    DataBaseFolder = @"D:\Restore\Database",
    BackupFolder = @"E:\Backups\MyApplication"
};
restorer.OnRestore += delegate(DBreeze.Storage.BackupRestorer.BackupRestorationProcess state)
{
    Console.WriteLine("Restore: " + state.ReadinessInProcent + "%");
};
restorer.StartRestoration();
```

`BackupRestorer` writes numbered files to one destination. For a database with alternative locations, restore into a staging directory. With all engines stopped, place each data file and its `.rol` and `.rhp` companions in the intended folder. Verify the destination rules before opening the restored database. Reusing the source folders can direct writes back to the original database.

### 2.6 Text encryption initialization

`UseTextEncryptor = true` affects new or empty text-search tables. It does not transparently rewrite existing plain-text indexes. Keep the same key/IV available for every future read. To migrate, configure the encryptor first, migrate into a new table inside a transaction, then swap tables only after the transaction has ended successfully:

```csharp
using (var tran = engine.GetTransaction())
{
    tran.SynchronizeTables("ArticlesText", "ArticlesText_encrypted");
    tran.Support_Migration_EncryptTextSearchTable(
        "ArticlesText", "ArticlesText_encrypted");
    tran.Commit();
}

engine.Scheme.DeleteTable("ArticlesText");
engine.Scheme.RenameTable("ArticlesText_encrypted", "ArticlesText");
```

Do not delete the source until the migrated table has been committed and verified.

### 2.7 Remote instance (advanced)

`DBreezeEngine` deliberately rejects `Storage = RemoteInstance`. Use `DBreezeRemoteEngine`, which initializes lazily on its first `GetTransaction()` or `Scheme` access. The application supplies transport; `IRemoteInstanceCommunicator.Send` must deliver one protocol message to a trusted server-side `RemoteTablesHandler.ParseProtocol` and return its response.

```csharp
var configuration = new DBreezeConfiguration
{
    Storage = DBreezeConfiguration.eStorage.RemoteInstance,
    DBreezeDataFolderName = "tenant-a/database-1",
    RICommunicator = myRemoteCommunicator
};

var remoteEngine = new DBreezeRemoteEngine(configuration);
using (var tran = remoteEngine.GetTransaction())
{
    // Normal Transaction API.
}
```

Remote `Scheme.DeleteTable` removes the name and releases the engine’s open handle. The server files remain on disk. A table mapped to a local folder follows the local disk rules.

Keep a server handler alive while its clients are connected. Coordinate connection shutdown with outstanding operations. A lost open response or an undelivered close can leave a handle open on the server.

After a communication failure, avoid automatically replaying `Open`, `Close` or `Delete`. Check the outcome before retrying. A failed remote close during `DeleteTable` or `RenameTable` raises `DBreezeException` before the schema changes.

The application must authenticate the endpoints, protect the connection, frame messages and serialize requests. Remote storage does not support `RestoreTableFromTheOtherFile`.

### 2.8 Operability and diagnostics

| Engine member | Use |
|:--------------|:----|
| `DBisOperable` | `false` after a fatal engine/storage error or disposal. |
| `DBisOperableReason` | Short reason associated with the non-operable state. Log it together with the full exception. |
| `Disposed` | Thread-safe disposal state. |
| `BackgroundTasksExternalNotifier` | Lightweight callback for background events; invoked through the thread pool. Do not block or throw. |
| `Diagnostic_GetActiveTransactionsState()` | Snapshot of active transaction/write-reservation state for diagnostics. |
| `Resources` | Engine-owned synchronized memory/disk resource dictionary. |

Inspect `DBreezeException.InnerException` to identify the original cause. Avoid matching exact exception messages.

Never suppress an initialization/recovery exception and open another engine on the same files. Fix or restore the files first.

For local recovery, keep the schema, transaction journal, table numbers, placement rules and all participating directories together. A missing or truncated file can prevent startup. Verify the complete file set independently before opening a backup. A successful open alone cannot establish that every table is present.

For remote recovery, use the same server and restore any local table paths on the client, including each data file and its `.rol` and `.rhp` companions. Custom transports must pass recovery commands 13 and 14 to the server. Keep all clients offline while restoring a consistent copy.

For MEMORY tables, account for the shared read cache as well as per-request allocations.

If a remote `Commit()` has no confirmed outcome, dispose the failed engine and reopen the same database. A lost reply can follow a successful write. Store an operation ID and its result in the same durable transaction as the change. Check that ID under the same table reservations before retrying.

Use `Transaction.Commit()` for ordinary writes. If you manage `TransactionsJournal` directly, keep the engine and communicator alive. `FinishTransaction` rejects concurrent completion and late additions to the same group. A retry in that journal instance resumes at the first participant that threw. Make the callback safe to retry. Callback progress is held in memory.

## 3. Transaction Lifetime, Threading, and Locking

### 3.1 Basic transaction

```csharp
using (var tran = engine.GetTransaction())
{
    tran.Insert<int, string>("users", 1, "Alice");
    tran.Commit();
}
```

- Dispose every transaction, normally with `using`.
- Disposal rolls back changes since the last successful `Commit()`, including all writes if there was no commit.
- Keep the `using` scope short even after `Commit()`. A conflicting writer can wait until the transaction has finished releasing its tables.
- `Rollback()` explicitly reverts changes since the last successful `Commit()` and keeps the transaction usable.
- A transaction may execute several modify/commit cycles.
- Only one transaction may be active per engine and managed thread. A second `GetTransaction()` throws `DBreezeException` with `NESTED TRANSACTIONS ARE NOT ALLOWED`, before acquiring locks, and leaves the first transaction usable. `Commit()` and `Rollback()` keep the transaction active; dispose it before opening the next one.
- If a failed write reservation terminates the transaction, dispose it before retrying. Further table access, `Commit()` or `Rollback()` on the terminated object throws `DBreezeException`. Session locks last until disposal.

### 3.2 Thread affinity and async

A transaction records `ManagedThreadId`. Assigning a different number does not transfer ownership. State-changing operations (`Insert`, remove, commit, rollback, vector/text writes, etc.) must execute on that owner thread. Prefer one transaction per worker thread. Read APIs have limited support for parallel reads from one transaction, but separate read transactions are simpler and safer.

Do all asynchronous I/O before opening the transaction. Do not `await`, `Task.Run(...).Wait()`, or block on network I/O while holding DB locks.

```csharp
// Correct: asynchronous work has completed before the transaction exists.
HttpResponseMessage response = await client.GetAsync(url).ConfigureAwait(false);
byte[] payload = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);

using (var tran = engine.GetTransaction())
{
    tran.Insert<long, byte[]>("http-cache", requestId, payload);
    tran.Commit();
}
```

Lazy sequences must be enumerated while both the transaction and enumerator are alive. Do not return `SelectForward(...)`, `VectorsGetAll(...)`, or another DBreeze enumerable from a disposed transaction. `foreach` disposes the enumerator on `break` or exception.

### 3.3 `GetTransaction` table locks versus `SynchronizeTables`

Use `SHARED` or `EXCLUSIVE` and the same pattern syntax as `SynchronizeTables`. A null element, empty pattern, malformed `#` segment or unknown lock type fails on the calling thread before it waits.

```csharp
using (var tran = engine.GetTransaction(
    eTransactionTablesLockTypes.EXCLUSIVE, "accounts", "ledger"))
{
    // The listed table session was acquired before the transaction was returned.
}
```

- `GetTransaction()` creates the normal transaction used by most code.
- `GetTransaction(EXCLUSIVE, tables)` waits until conflicting shared/exclusive sessions release those tables.
- `GetTransaction(SHARED, tables)` allows other shared sessions but waits against an exclusive session.
- `SynchronizeTables(...)` atomically reserves the complete future write set inside a transaction and prevents opposite table-acquisition order from deadlocking. The group stays reserved until cleanup of all its trees has finished. Writers outside the group can proceed if they have no other conflicts.

Call `SynchronizeTables` exactly once with the complete write set, before the first modification, when a transaction may modify multiple tables/patterns:

```csharp
using (var tran = engine.GetTransaction())
{
    tran.SynchronizeTables("accounts", "ledger", "audit_*");
    tran.Insert<long, decimal>("accounts", accountId, balance);
    tran.Insert<long, decimal>("ledger", entryId, delta);
    tran.Commit();
}
```

Single-table writes independent of existing data need no explicit synchronization: the first modification reserves the table automatically. For **read–modify–write or check–then–write**, call `SynchronizeTables` **before the first dependent read**, even for one table. Otherwise concurrent transactions can read the same balance and overwrite each other's increment (lost update).

```csharp
using (var tran = engine.GetTransaction())
{
    tran.SynchronizeTables("account"); // Reserve before reading.
    var row = tran.Select<string, decimal>("account", "balance");
    decimal balance = row.Exists ? row.Value : 0m;
    tran.Insert<string, decimal>("account", "balance", balance + 100m);
    tran.Commit();
}
```

All competing read–modify–write paths must reserve before reading. Keep `NotifyAhead_WhenWriteTablePossibleDeadlock = true`: it rejects an unreserved second write table, but does not detect this single-table race.

### 3.4 Read visibility and lazy values

`ValuesLazyLoadingIsOn` defaults to `true`: iterator rows carry the key plus a pointer and load `row.Value` on demand. Set it to `false` when nearly every value will be consumed or values must be materialized immediately during enumeration.

`NestedTable.SelectDirect` uses the child’s own `ValuesLazyLoadingIsOn` setting. With `false`, the result retains the value read during the call. With `true`, an in-place update before first access can change the value you observe. `Transaction.SelectDirect` always materializes the value.

`ToList()`/`ToArray()` collect rows without forcing their values to load. After their original transaction ends, an unloaded `Value`, a partial read requiring storage, `LinkToValue`, nested-table access, and datablock/object reads throw `DBreezeException` with `ROW READ REQUIRES AN ACTIVE TRANSACTION. Load the required data before disposing the transaction.` Opening another transaction does not revive old rows. Engine shutdown and coordinator termination (including deadlock) also end the row lifetime.

Saved `Key`, `Exists`, and `TableName` remain accessible. Fully loaded values, including eager, null, and empty values, remain available from memory; `GetValuePart()` can slice a fully loaded value after disposal. Eager value loading does not load referenced datablocks or nested tables. Finish concurrent reads before disposal; this lifetime check does not provide snapshot isolation.

To carry independent data outside the transaction, copy the required keys and values inside it:

```csharp
List<KeyValuePair<int, string>> snapshot;
using (var tran = engine.GetTransaction())
{
    snapshot = tran.SelectForward<int, string>("events")
        .Select(row => new KeyValuePair<int, string>(row.Key, row.Value))
        .ToList();
}
```

Alternatively, set `tran.ValuesLazyLoadingIsOn = false` before enumeration to keep eager `Row.Value` results after disposal. Fully loaded values are also reusable when explicitly read inside the transaction. No automatic loading takes place during disposal.

`AsReadVisibilityScope: true` requests a read-visibility cursor isolated from subsequent writes made through the current transaction. This is useful when modifying the same table during traversal:

```csharp
using (var tran = engine.GetTransaction())
{
    tran.SynchronizeTables("events");
    foreach (var row in tran.SelectForward<int, string>(
        "events", AsReadVisibilityScope: true))
    {
        if (row.Value == "expired")
            tran.RemoveKey<int>("events", row.Key);
    }
    tran.Commit();
}
```

A new lookup on a live existing NestedTable refreshes its read root after another writer commits. Rollback of a parent expansion restores the addresses of slots that existed before the expansion, including handles first opened after the move. You can continue writing through those handles in the same transaction. Reacquire the parent by key after a move before opening a child from a parent Row. Reopen missing slots after creation. Do not reuse a child after deleting its parent. When ChangeKey replaces another parent, open source slots move with it. Stop writing through the old destination handle. Reopen the destination after Commit. Rollback restores both original parents and their existing slots.

Handle I/O failures both during writes and at `Commit()`. Updates to disk tables can stay buffered until commit or reach storage earlier. Only a successful commit confirms the transaction.

In MEMORY, budget for the original bytes of overwritten ranges and their index until Commit or Rollback. Multiple writes to the same byte in one transaction preserve its original value once.

A fresh scoped lookup after `RemoveAllKeys(table, true)` sees the recreated empty store until commit. Reacquire references after recreation. Rollback cannot recover the old file. A logical clear (`false`) preserves committed visibility until commit. A writer can keep using ordinary `Select` after commit, including for subsequent draft edits. A lazy value can observe an in-place update made after selection. Read or copy the required bytes before depending on an earlier value.

Advanced modifiers:

- `ReadVisibilityScopeModifier_GenerateNewTableForRead = true` forces a fresh read table for the next visibility-scope request instead of reusing the cached read table.
- `ReadVisibilityScopeModifier_DirtyRead = true` only applies with the previous flag and may include uncommitted changes visible at the moment of the request.

Keep both defaults unless implementing a deliberate visibility algorithm.

## 4. Exact Public `Transaction` API (97 Methods)

The count includes `Dispose`. Use the parameter names below for named arguments.

### 4.1 Lifecycle and synchronization (5)

```csharp
public void Dispose();
public void Commit();
public void Rollback();
public void SynchronizeTables(IList<string> tablesNamesPatterns);
public void SynchronizeTables(params string[] tablesNamesPatterns);
```

### 4.2 Key/value writes (14)

```csharp
public void Insert<TKey, TValue>(string tableName, TKey key, TValue value);
public void Insert<TKey, TValue>(string tableName, TKey key, TValue value,
    out byte[] refToInsertedValue);
public void Insert<TKey, TValue>(string tableName, TKey key, TValue value,
    out byte[] refToInsertedValue, out bool WasUpdated);
public void Insert<TKey, TValue>(string tableName, TKey key, TValue value,
    out byte[] refToInsertedValue, out bool WasUpdated, bool dontUpdateIfExists);

public void InsertPart<TKey, TValue>(string tableName, TKey key, TValue value,
    uint startIndex);
public void InsertPart<TKey, TValue>(string tableName, TKey key, TValue value,
    uint startIndex, out byte[] refToInsertedValue);
public void InsertPart<TKey, TValue>(string tableName, TKey key, TValue value,
    uint startIndex, out byte[] refToInsertedValue, out bool WasUpdated);

public void RemoveKey<TKey>(string tableName, TKey key);
public void RemoveKey<TKey>(string tableName, TKey key, out bool WasRemoved);
public void RemoveKey<TKey>(string tableName, TKey key,
    out bool WasRemoved, out byte[] deletedValue);
public void RemoveAllKeys(string tableName, bool withFileRecreation);

public void ChangeKey<TKey>(string tableName, TKey oldKey, TKey newKey);
public void ChangeKey<TKey>(string tableName, TKey oldKey, TKey newKey,
    out byte[] ptrToNewKey);
public void ChangeKey<TKey>(string tableName, TKey oldKey, TKey newKey,
    out byte[] ptrToNewKey, out bool WasChanged);
```

### 4.3 Data blocks (4)

```csharp
public byte[] InsertDataBlock(string tableName, byte[] initialPointer, byte[] data);
public byte[] InsertDataBlockWithFixedAddress<TValue>(
    string tableName, byte[] initialPointer, TValue data);
public byte[] SelectDataBlock(string tableName, byte[] ptrToDataBlock);
public TValue SelectDataBlockWithFixedAddress<TValue>(
    string tableName, byte[] ptrToDataBlock);
```

### 4.4 Batch-write helpers (3)

```csharp
public void InsertRandomKeySorter<TKey, TValue>(
    string tableName, TKey key, TValue value);
public void RemoveRandomKeySorter<TKey>(string tableName, TKey key);
public void Technical_SetTable_OverwriteIsNotAllowed(string tableName);
```

### 4.5 Objects, nested tables, dictionaries, and sets (14)

```csharp
public TIdentity ObjectGetNewIdentity<TIdentity>(
    string tableName, byte[] addressOfIdentity = null, uint seed = 1);
public DBreeze.Objects.DBreezeObjectInsertResult<TObject> ObjectInsert<TObject>(
    string tableName, DBreeze.Objects.DBreezeObject<TObject> toInsert,
    bool speedUpdate = false);
public void ObjectRemove(string tableName, byte[] index, bool speedUpdate = false);
public DBreeze.Objects.DBreezeObject<TVal> ObjectGetByFixedAddress<TVal>(
    string tableName, byte[] address);

public NestedTable InsertTable<TKey>(string tableName, TKey key, uint tableIndex);
public NestedTable SelectTable<TKey>(string tableName, TKey key, uint tableIndex);

public void InsertDictionary<TTableKey, TDictionaryKey, TDictionaryValue>(
    string tableName, TTableKey key,
    Dictionary<TDictionaryKey, TDictionaryValue> value,
    uint tableIndex, bool withValuesRemove);
public void InsertDictionary<TDictionaryKey, TDictionaryValue>(
    string tableName, Dictionary<TDictionaryKey, TDictionaryValue> value,
    bool withValuesRemove);
public Dictionary<TDictionaryKey, TDictionaryValue>
    SelectDictionary<TTableKey, TDictionaryKey, TDictionaryValue>(
        string tableName, TTableKey key, uint tableIndex);
public Dictionary<TDictionaryKey, TDictionaryValue>
    SelectDictionary<TDictionaryKey, TDictionaryValue>(string tableName);

public void InsertHashSet<TTableKey, THashSetKey>(
    string tableName, TTableKey key, HashSet<THashSetKey> value,
    uint tableIndex, bool withValuesRemove);
public void InsertHashSet<THashSetKey>(
    string tableName, HashSet<THashSetKey> value, bool withValuesRemove);
public HashSet<THashSetKey> SelectHashSet<TTableKey, THashSetKey>(
    string tableName, TTableKey key, uint tableIndex);
public HashSet<THashSetKey> SelectHashSet<THashSetKey>(string tableName);
```

### 4.6 Aggregates (3)

```csharp
public ulong Count(string tableName);
public Row<TKey, TValue> Min<TKey, TValue>(string tableName);
public Row<TKey, TValue> Max<TKey, TValue>(string tableName);
```

### 4.7 Point reads (2)

```csharp
public Row<TKey, TValue> Select<TKey, TValue>(
    string tableName, TKey key, bool AsReadVisibilityScope = false);
public Row<TKey, TValue> SelectDirect<TKey, TValue>(
    string tableName, byte[] refToInsertedValue);
```

### 4.8 Traversal and multi-table merge (18)

```csharp
public IEnumerable<Row<TKey, TValue>> SelectForward<TKey, TValue>(
    string tableName, bool AsReadVisibilityScope = false);
public IEnumerable<Row<TKey, TValue>> SelectBackward<TKey, TValue>(
    string tableName, bool AsReadVisibilityScope = false);

public IEnumerable<Row<TKey, TValue>> SelectForwardStartFrom<TKey, TValue>(
    string tableName, TKey key, bool includeStartFromKey,
    bool AsReadVisibilityScope = false);
public IEnumerable<Row<TKey, TValue>> SelectBackwardStartFrom<TKey, TValue>(
    string tableName, TKey key, bool includeStartFromKey,
    bool AsReadVisibilityScope = false);

public IEnumerable<Row<TKey, TValue>> SelectForwardFromTo<TKey, TValue>(
    string tableName, TKey startKey, bool includeStartKey,
    TKey stopKey, bool includeStopKey, bool AsReadVisibilityScope = false);
public IEnumerable<Row<TKey, TValue>> SelectForwardFromTo<TKey, TValue>(
    string tableName, TKey startKey, bool includeStartKey,
    TKey stopKey, bool includeStopKey, int grabSomeLeadingRecords,
    bool AsReadVisibilityScope = false);
public IEnumerable<Row<TKey, TValue>> SelectBackwardFromTo<TKey, TValue>(
    string tableName, TKey startKey, bool includeStartKey,
    TKey stopKey, bool includeStopKey, bool AsReadVisibilityScope = false);
public IEnumerable<Row<TKey, TValue>> SelectBackwardFromTo<TKey, TValue>(
    string tableName, TKey startKey, bool includeStartKey,
    TKey stopKey, bool includeStopKey, int grabSomeLeadingRecords,
    bool AsReadVisibilityScope = false);

public IEnumerable<Row<TKey, TValue>> Multi_SelectForwardFromTo<TKey, TValue>(
    HashSet<string> tables, TKey startKey, bool includeStartKey,
    TKey stopKey, bool includeStopKey, bool AsReadVisibilityScope = false);
public IEnumerable<Row<TKey, TValue>> Multi_SelectBackwardFromTo<TKey, TValue>(
    HashSet<string> tables, TKey startKey, bool includeStartKey,
    TKey stopKey, bool includeStopKey, bool AsReadVisibilityScope = false);

public IEnumerable<Row<TKey, TValue>> SelectForwardStartsWith<TKey, TValue>(
    string tableName, TKey startWithKeyPart,
    bool AsReadVisibilityScope = false);
public IEnumerable<Row<TKey, TValue>> SelectBackwardStartsWith<TKey, TValue>(
    string tableName, TKey startWithKeyPart,
    bool AsReadVisibilityScope = false);
public IEnumerable<Row<TKey, TValue>>
    SelectForwardStartsWithClosestToPrefix<TKey, TValue>(
        string tableName, TKey startWithClosestPrefix,
        bool AsReadVisibilityScope = false);
public IEnumerable<Row<TKey, TValue>>
    SelectBackwardStartsWithClosestToPrefix<TKey, TValue>(
        string tableName, TKey startWithClosestPrefix,
        bool AsReadVisibilityScope = false);

public IEnumerable<Row<TKey, TValue>> SelectForwardSkip<TKey, TValue>(
    string tableName, ulong skippingQuantity,
    bool AsReadVisibilityScope = false);
public IEnumerable<Row<TKey, TValue>> SelectBackwardSkip<TKey, TValue>(
    string tableName, ulong skippingQuantity,
    bool AsReadVisibilityScope = false);
public IEnumerable<Row<TKey, TValue>> SelectForwardSkipFrom<TKey, TValue>(
    string tableName, TKey key, ulong skippingQuantity,
    bool AsReadVisibilityScope = false);
public IEnumerable<Row<TKey, TValue>> SelectBackwardSkipFrom<TKey, TValue>(
    string tableName, TKey key, ulong skippingQuantity,
    bool AsReadVisibilityScope = false);
```

### 4.9 Table replacement (1)

```csharp
public void RestoreTableFromTheOtherFile(
    string tableName, string newTableFullPath,
    bool sourceTableBelongsToEngine = false);
```

### 4.10 Text search (7)

```csharp
public void TextInsert(string tableName, byte[] documentId,
    string containsWords = "", string fullMatchWords = "",
    bool deferredIndexing = false, int containsMinimalLength = 3);
public void TextAppend(string tableName, byte[] documentId,
    string containsWords = "", string fullMatchWords = "",
    bool deferredIndexing = false, int containsMinimalLength = 3,
    bool encryptedTable = false);
public void TextRemove(string tableName, byte[] documentId,
    string fullMatchWords, bool deferredIndexing = false,
    int containsMinimalLength = 3);
public void TextRemoveAll(string tableName, byte[] documentId,
    bool deferredIndexing = false);
public Dictionary<byte[], HashSet<string>> TextGetDocumentsSearchables(
    string tableName, HashSet<byte[]> documentIds);
public DBreeze.TextSearch.TextSearchTable TextSearch(string tableName);
public void Support_Migration_EncryptTextSearchTable(
    string oldTableName, string newTableName);
```

### 4.11 Vectors (8 methods)

```csharp
public long VectorsCount<TVector>(string tableName,
    VectorTableParameters<TVector> vectorTableParameters = null,
    bool onlyDeletedCount = false);
public IEnumerable<(long, TVector)> VectorsGetByExternalId<TVector>(
    string tableName, List<long> externalIds,
    VectorTableParameters<TVector> vectorTableParameters = null,
    bool ignoreDeleted = true);
public IEnumerable<(long, TVector)> VectorsGetAll<TVector>(
    string tableName,
    VectorTableParameters<TVector> vectorTableParameters = null,
    bool ignoreDeleted = true);

public void VectorsInsert(string tableName,
    IList<(long, float[])> vectors,
    VectorTableParameters<float[]> vectorTableParameters = null);
public void VectorsInsert(string tableName,
    IList<(long, double[])> vectors,
    VectorTableParameters<double[]> vectorTableParameters = null);
public void VectorsRemove<TVector>(string tableName, List<long> externalIds,
    VectorTableParameters<TVector> vectorTableParameters = null);

public IEnumerable<(long externalId, float distance)> VectorsSearchSimilar(
    string tableName, float[] queryVector, int quantity = 10,
    VectorTableParameters<float[]> vectorTableParameters = null,
    bool ignoreDeleted = true);
public IEnumerable<(long externalId, double distance)> VectorsSearchSimilar(
    string tableName, double[] queryVector, int quantity = 10,
    VectorTableParameters<double[]> vectorTableParameters = null,
    bool ignoreDeleted = true);
```

### 4.12 Ranked text and hybrid search (18 methods)

Import `DBreeze.TextBM25`. See [the complete transaction example](#91-bm25-bm25f-and-hybrid-rrf).

```csharp
public void TextBM25Create(string tableName, BM25Definition schema);
public void TextBM25Insert(string tableName, BM25Document document);
public void TextBM25Insert(string tableName, BM25Document document, bool deferredIndexing);
public void TextBM25InsertBatch(string tableName, IEnumerable<BM25Document> documents);
public void TextBM25InsertBatch(string tableName, IEnumerable<BM25Document> documents, bool deferredIndexing);
public void TextBM25Remove(string tableName, long id);
public void TextBM25Remove(string tableName, long id, bool deferredIndexing);
public void TextBM25RemoveBatch(string tableName, IEnumerable<long> ids);
public void TextBM25RemoveBatch(string tableName, IEnumerable<long> ids, bool deferredIndexing);
public ulong TextBM25Pending(string tableName);
public BM25Result TextBM25Search(string tableName, BM25Query query);
public BM25Result TextVectorSearch(string tableName, BM25Query query);
public BM25Result TextHybridRRFSearch(string tableName, BM25Query query);
public BM25Stats TextBM25Stats(string tableName);
public BM25Stats TextBM25Verify(string tableName);
public BM25Verification TextBM25VerifySummary(string tableName);
public void TextBM25Rebuild(string tableName, string graphTable = null);
public int TextBM25Compact(string tableName);
```

Public transaction state (not part of the 97-method count):

```csharp
public int ManagedThreadId;
public long CreatedUdt;
public RandomKeySorter RandomKeySorter;
public bool ValuesLazyLoadingIsOn { get; set; }
public bool ReadVisibilityScopeModifier_GenerateNewTableForRead;
public bool ReadVisibilityScopeModifier_DirtyRead;
```

## 5. Core Transaction Recipes and Semantics

### 5.1 Insert, select, direct pointer, and aggregates

Keys are unique inside a table. DBreeze stores neither generic type metadata nor a schema declaration; callers must use the same byte-compatible key/value types when reading.

```csharp
byte[] pointer;
bool wasUpdated;

using (var tran = engine.GetTransaction())
{
    tran.Insert<int, string>(
        "users", 100, "Alice",
        out pointer, out wasUpdated,
        dontUpdateIfExists: true);
    tran.Commit();
}

using (var tran = engine.GetTransaction())
{
    Row<int, string> row = tran.Select<int, string>("users", 100);
    if (row.Exists)
        Console.WriteLine(row.Value);

    // The 8-byte link remains useful while the physical row has not moved/recreated.
    Row<int, string> direct = tran.SelectDirect<int, string>("users", pointer);

    ulong count = tran.Count("users");
    Row<int, string> min = tran.Min<int, string>("users");
    Row<int, string> max = tran.Max<int, string>("users");
    if (min.Exists && max.Exists) { /* use min.Key / max.Key */ }
}
```

Always check `Row.Exists` before reading `Key`, `Value`, object data, or data-block links. A direct pointer is not a durable business identifier: table recreation, compaction/replacement, or row rewrites can invalidate it.

Use a link from `Insert` or `Row.LinkToValue` for the same table. Empty links, offsets in the reserved root and offsets outside the positive `Int64` range return a missing row. A plausible offset alone cannot establish record identity. A truncated full value raises `InvalidOperationException` when loaded, which can occur on first access to a lazy value.

Treat the bytes in `Row<TKey,TValue>.LinkToValue` as read-only. A link can become stale when a record moves or a table is recreated. Use a fresh `SelectDirect` result when you need the key and value from another record.

### 5.2 Partial values

`Insert`, `InsertPart` and `ChangeKey` reject null keys with `DBreezeException` (`KEY_CANT_BE_NULL`), including writable nested tables. `ChangeKey` checks both keys before lookup, even for a missing source. Empty keys are valid. A regular `Insert` can store a null value. If the engine rejects a null partial value or an oversized key, earlier edits remain pending. Call `Rollback()` to discard them.

`InsertPart` overwrites bytes starting at zero-based `startIndex`; the resulting value cannot exceed `Int32.MaxValue` bytes. It is intended for byte-compatible fixed layouts, not for patching an arbitrary serializer format.

```csharp
using (var tran = engine.GetTransaction())
{
    byte[] rowPointer;
    bool wasUpdated;
    tran.InsertPart<int, byte[]>(
        "fixed-layout", 42,
        new byte[] { 0x01, 0x02, 0x03 },
        16, out rowPointer, out wasUpdated);
    tran.Commit();
}
```

You can reuse the patch array after `InsertPart` returns successfully. Growth and forced relocation can allocate a full record. `NestedTable.InsertPart` reports `WasUpdated` for an existing key.

When overwrite is disabled, `InsertPart` writes an existing record at a new address even if the old reservation has enough space. After commit, the previous address still reads the previous value.

### 5.3 Remove, rename, and destructive clear

```csharp
using (var tran = engine.GetTransaction())
{
    bool removed;
    byte[] deletedValue;
    tran.RemoveKey<int>("events", 99, out removed, out deletedValue);

    byte[] newPointer;
    bool changed;
    tran.ChangeKey<int>("events", 42, 100, out newPointer, out changed);
    tran.Commit();
}
```

`RemoveAllKeys(table, false)` is the normal transactional clear. `RemoveAllKeys(table, true)` recreates the physical table files immediately, resets nested-table state, can disrupt concurrent readers, and must be treated as destructive/non-rollbackable maintenance. Do not use the absence of `Commit()` as a safety mechanism for the recreation form.

### 5.4 Data blocks

Data blocks keep large payload bytes outside the indexed row. A block payload is still a CLR `byte[]`/serialized `TValue`, so its practical limit is `Int32.MaxValue`, not greater than 2 GB.

For direct `StorageLayer` access, use a numeric file name with backup enabled. The path identifies the data file and its `.rol` and `.rhp` companions.

For raw reads, use `StorageLayer.Length` as the confirmed boundary of the open storage. The physical tail can remain readable after rollback or reopening. Use ordinary transaction reads to check which rows are committed.

You can reuse a byte array passed to a data-block write or built-in `StorageLayer` write after the call succeeds. `Commit()` controls publication.

Pass `null` to allocate a new block. On update, use the descriptor returned by the same table. A descriptor identifies a location in the original storage.

- `Transaction.InsertDataBlock` and `NestedTable.InsertDataBlock` return a 16-byte descriptor on success. If a row stores it, write the returned descriptor to that row in the same transaction before `Commit`, even when the payload retains its offset.
- `InsertDataBlockWithFixedAddress<T>` returns a 16-byte identifier. Persist it when the block is created. Updates return the existing identifier and write the new payload descriptor behind it.
- `SelectDataBlock` and `SelectDataBlockWithFixedAddress<T>` read directly from transaction plus pointer.

An empty `byte[]` sets the logical length to zero. Reusing an existing reservation preserves its offset and capacity. A `null` payload reads back as `null`.

```csharp
byte[] fixedAddress;
using (var tran = engine.GetTransaction())
{
    fixedAddress = tran.InsertDataBlockWithFixedAddress<byte[]>(
        "documents", null, Encoding.UTF8.GetBytes("payload"));
    tran.Insert<int, byte[]>("documents", 1, fixedAddress);
    tran.Commit();
}

using (var tran = engine.GetTransaction())
{
    Row<int, byte[]> row = tran.Select<int, byte[]>("documents", 1);
    if (row.Exists)
    {
        byte[] payload1 = tran.SelectDataBlockWithFixedAddress<byte[]>(
            "documents", row.Value);
        byte[] payload2 = row.GetDataBlockWithFixedAddress<byte[]>(0);
    }
}
```

#### DataAsTree

Construct `DBreeze.DataStructures.DataAsTree` with the table name and current transaction. Synchronize the table before writing. `AddNodes` consumes the source once. Arrays and ordinary lists share a counter write. An iterator can run application code between items. If an input or iterator error is caught, `Commit` keeps completed nodes. Use `Rollback` for all-or-nothing processing and obtain fresh objects for the retry. Explicit positive node IDs can advance the automatic counter.

`GetChildren()` and `GetFirstLevelChildrenNodesByParentId(id)` read immediate children. Set `NodeContent` explicitly when renaming to retain data. A null value clears it. Use a consistent culture for writes. Pass the stored lowercase prefix to `GetNodesByName`. A rename or removal across cultures may scan the name index.

### 5.5 Ordered bulk insert, update, and delete

Measure the whole operation through `Commit()`, including any sorting and buffering. Test with your key distribution, payload sizes and transaction sizes. Track both allocated bytes and peak memory.

DBreeze orders serialized key bytes. Ascending keys let the engine reuse its traversal path and can reduce disk I/O. Sorting by value does not provide this benefit.

Choose a strategy that preserves the required order of operations for each key.

| Input/workload | Preferred strategy | Important trade-off |
|:---------------|:-------------------|:--------------------|
| Ascending insert | Direct `Insert` in one transaction | Fast path; no RKS buffering or sorting cost. |
| Random insert | Pre-sort and call `Insert`, or use RKS | Pre-sort is leaner when the complete batch already fits application memory; RKS also coalesces duplicate keys. |
| Ascending update | Direct `Insert` for the existing keys | An update uses the same `Insert` API and benefits from the same ordering. |
| Random update | Pre-sort or use RKS | Consider `Technical_SetTable_OverwriteIsNotAllowed` only when measured speed justifies file growth. |
| Random delete | Sort ascending, then call `RemoveKey` | Usually avoids the branch churn of random direct deletes; RKS Remove is the buffered alternative. |
| Mixed insert/remove | RKS with explicit bounded `Flush` | RKS preserves one final operation per serialized key and flushes remaining removes before inserts. |

For insert-only writes, call `tx.Insert(table, key, value, out address, out wasUpdated, dontUpdateIfExists: true)`. With this option, `wasUpdated` is `true` when the encoded key already existed and the value was left untouched. A `false` result means the transaction inserted a new row.

Normalize the batch first. The upserts and deletes below are duplicate-free and disjoint, so sorting cannot change the intended final state.

```csharp
List<KeyValuePair<long, byte[]>> upserts = LoadFinalUpserts();
List<long> deletes = LoadFinalDeletes();

upserts.Sort(delegate(KeyValuePair<long, byte[]> x,
                      KeyValuePair<long, byte[]> y)
{
    return x.Key.CompareTo(y.Key);
});
deletes.Sort();

using (var tran = engine.GetTransaction())
{
    tran.SynchronizeTables("events");

    // Insert creates a missing key and updates an existing key.
    foreach (KeyValuePair<long, byte[]> item in upserts)
        tran.Insert<long, byte[]>("events", item.Key, item.Value);

    foreach (long key in deletes)
        tran.RemoveKey<long>("events", key);

    tran.Commit();
}
```

Do not sort order-dependent operations blindly. If one key occurs several times, first reduce it to the required final mutation while preserving application semantics. An unstable sort can otherwise reorder same-key updates or an insert/remove pair.

#### RandomKeySorter.Flush(tableName) and Flush()

Use `tran.RandomKeySorter.Insert(...)` and `.Remove(...)` or the transaction helpers `InsertRandomKeySorter` and `RemoveRandomKeySorter` to queue changes. Within each table's pending batch, the last operation for each serialized key wins. Each flush applies removals first and inserts second, with each group sorted by serialized key bytes.

- `tran.RandomKeySorter.Flush(tableName)` applies only that table's pending changes to the current transaction and clears its batch on success. Other tables stay buffered. If the table has no pending changes, the call does nothing.
- `tran.RandomKeySorter.Flush()` applies all pending table batches in the current transaction.

**Flushing does not commit the transaction.** An ordinary `tran.Select` sees the transaction's applied changes. Flush the relevant table before reading a queued change. `tran.Rollback()` discards pending batches and undoes changes applied by earlier flushes since the last successful commit. `tran.Commit()` automatically flushes all remaining batches before committing.

To limit sorter memory, flush explicitly in chunks. `AutomaticFlushLimitQuantityPerTable` does not trigger a flush. Each chunk is sorted independently. Keep any supplied `byte[]` value unchanged until its batch is flushed, committed or discarded.

```csharp
const int flushEvery = 100000;
IList<PendingChange> changes = LoadRandomChanges();

using (var tran = engine.GetTransaction())
{
    tran.SynchronizeTables("events");

    for (int i = 0; i < changes.Count; i++)
    {
        PendingChange change = changes[i];
        if (change.Remove)
            tran.RemoveRandomKeySorter<long>("events", change.Key);
        else
            tran.InsertRandomKeySorter<long, byte[]>(
                "events", change.Key, change.Value);

        if ((i + 1) % flushEvery == 0)
            tran.RandomKeySorter.Flush("events");
    }

    tran.Commit(); // Applies the remaining batch and commits all chunks.
}
```

Keep the original sorter on each transaction. Reassigning the field does not redirect transaction methods. Direct calls on an assigned sorter still act on its original transaction.

For a large random update workload, append-oriented mutation can be combined with RKS:

```csharp
using (var tran = engine.GetTransaction())
{
    tran.SynchronizeTables("events");
    tran.Technical_SetTable_OverwriteIsNotAllowed("events"); // before first write

    for (int i = 0; i < updates.Count; i++)
    {
        KeyValuePair<long, byte[]> item = updates[i];
        tran.RandomKeySorter.Insert<long, byte[]>(
            "events", item.Key, item.Value);

        if ((i + 1) % 100000 == 0)
            tran.RandomKeySorter.Flush("events");
    }

    tran.Commit(); // flushes any remaining RKS operations
}
```

`Technical_SetTable_OverwriteIsNotAllowed` applies to the specified table across `Commit()` and `Rollback()` until `Transaction.Dispose()`. Set it before the updates you want to relocate. Measure both update time and file growth with representative data.

If keys are already in serialized ascending order and same-key coalescing is unnecessary, direct CRUD is normally preferable to RKS: RKS would add a dictionary, retained buffers, and another sort. Small batches and memory tables may show little or no ordering benefit.

Composite and `byte[]` keys must be sorted by the exact byte-lexicographic order described in [Ordered Bytes and Composite Keys](#7-ordered-bytes-and-composite-keys), not by a culture-sensitive string comparer or an arbitrary domain-object comparer. When that ordering is inconvenient, let RKS serialize and sort the keys.

### 5.6 Traversal selection guide

All traversal APIs are lazy and return keys in byte-lexicographic order.

| Need | Forward | Backward |
|:-----|:--------|:---------|
| Whole table | `SelectForward` | `SelectBackward` |
| Begin at a key | `SelectForwardStartFrom` | `SelectBackwardStartFrom` |
| Bounded range | `SelectForwardFromTo` | `SelectBackwardFromTo` |
| Key prefix | `SelectForwardStartsWith` | `SelectBackwardStartsWith` |
| Nearest existing prefix | `SelectForwardStartsWithClosestToPrefix` | `SelectBackwardStartsWithClosestToPrefix` |
| Skip N from edge | `SelectForwardSkip` | `SelectBackwardSkip` |
| Skip N from a key | `SelectForwardSkipFrom` | `SelectBackwardSkipFrom` |
| Merge equal schemas | `Multi_SelectForwardFromTo` | `Multi_SelectBackwardFromTo` |

For backward ranges, `startKey` is normally the high key and `stopKey` the low key.

```csharp
using (var tran = engine.GetTransaction())
{
    foreach (var row in tran.SelectForwardFromTo<int, string>(
        "events", 100, true, 200, false)) { }

    foreach (var row in tran.SelectBackwardFromTo<int, string>(
        "events", 200, true, 100, true)) { }

    foreach (var row in tran.SelectForwardSkipFrom<int, string>(
        "events", 100, 50UL)) { }

    foreach (var row in tran.SelectForwardStartsWith<string, byte[]>(
        "names", "Alex")) { }
}
```

The `grabSomeLeadingRecords` range overload adds records immediately before the forward start or immediately before the backward start in traversal order. It is useful for time intervals that may have begun outside the requested range.

Multi-table APIs merge rows from existing and missing tables into one sorted stream; `Row.TableName` identifies the source:

```csharp
var tables = new HashSet<string> { "events-eu", "events-us", "events-missing" };
using (var tran = engine.GetTransaction())
{
    foreach (var row in tran.Multi_SelectBackwardFromTo<long, string>(
        tables, Int64.MaxValue, true, Int64.MinValue, true))
    {
        Console.WriteLine(row.TableName + ": " + row.Key);
    }
}
```

Avoid `SelectForward(...).Where(...)` when a bounded/prefix key traversal can express the query; LINQ filtering usually scans more records.

`StartFrom` and `SkipFrom` accept a zero-length byte array as the smallest key. `StartFrom` obeys the inclusion flag. `SkipFrom` excludes the start before skipping rows. An empty prefix yields no rows. Use the unbounded traversal overload for the whole table.

### 5.7 Replacing a table file

With incremental backup enabled, allow time and space for a full copy of the transferred table. If archive finalization fails after replacement, verify the live table before any further maintenance. Start a new backup chain with a verified full copy of the closed database, including alternative folders.

Use `RestoreTableFromTheOtherFile` only during exclusive local disk maintenance. A successful replacement consumes the source files. Keep a backup. Transaction rollback does not undo the replacement.

- For an external source, use `sourceTableBelongsToEngine: false` and a dedicated offline file outside the numbered table directories. Keep its data file, `.rol` and `.rhp` separate from all live files. Avoid aliases and hard links to a live database.
- For a source in the same engine, synchronize both names and call `tx.RestoreTableFromTheOtherFile("orders", "donor", true)`. Use a temporary donor table.

Stop other access, including readers. Pending writes on either participating table raise `InvalidOperationException`. Commit or roll them back before retrying. An unknown internal source, a missing file or a zero-byte source raises `FileNotFoundException`. A valid empty table is accepted. A structurally invalid nonempty source raises `InvalidDataException`.

Allow space for a full copy when crossing volumes or consuming an external donor with active rollback. After success, reacquire rows, pointers and nested tables. Verify the destination before accessing the consumed donor or repeating the operation. The donor name can remain registered, and reopening it can create an empty table. Restoring from that empty table would clear the destination.

An `IOException` during cleanup can follow a completed replacement. After interruption, keep all files, including `.restore-*` remnants. Check the destination on a copy before retrying or cleaning up. A maintenance log entry recording only the start cannot determine the outcome.

## 6. Scheme API (6 Methods)

Tables do not need to be declared. `Scheme` manages existing table metadata and physical files.

```csharp
public string GetTablePathFromTableName(string userTableName);
public bool IfUserTableExists(string userTableName);
public List<string> GetUserTableNamesStartingWith(string mask);
public void DeleteTable(string userTableName);
public void RenameTable(string oldUserTableName, string newUserTableName);
public void Dispose();
```

Usage:

```csharp
if (engine.Scheme.IfUserTableExists("old-users"))
    engine.Scheme.RenameTable("old-users", "users");

List<string> shards = engine.Scheme.GetUserTableNamesStartingWith("users-");
string path = engine.Scheme.GetTablePathFromTableName("users");
```

- `DeleteTable` removes the table name. For a local disk table, it also deletes the table and rollback files. Remote server files remain in place. Transaction rollback cannot undo the deletion.
- After an internal restore, verify the destination and dispose the transaction before removing the temporary donor name. Do this before closing the engine.

- Before `RenameTable` replaces a local DISK destination, the engine requires the source data file, `.rol` and `.rhp`. A newly initialized all-zero root cannot replace another table. A committed empty table is valid. A missing source file raises `DBreezeException` before the destination is replaced.

- `DeleteTable` and `RenameTable` reject an in-use destination with `DBreezeException` wrapping `InvalidOperationException`. A busy source delays rename outside a transaction. A thread with an active transaction on this engine gets an error for a busy source. Dispose transactions before maintenance. Never wait for a rename task while holding the source. Check whether replacing the destination is still appropriate before retrying. Renaming across storage locations is rejected.
- `GetUserTableNamesStartingWith(String.Empty)` lists all user tables.
- Use `IfUserTableExists` to check registration. `GetTablePathFromTableName` returns `String.Empty` for an unregistered name. For a registered table, an explicit memory rule returns `"MEMORY"`. A MEMORY engine with no matching rule can return a numeric table identifier as a string. Never use that identifier as a file path. A registered name alone does not establish that its data files are present. Store application identifiers independently of table paths and file numbers.
- Do not call `engine.Scheme.Dispose()` yourself. `DBreezeEngine` owns and disposes its Scheme. The method is public because `Scheme` implements `IDisposable`.

## 7. Ordered Bytes and Composite Keys

### 7.1 Conversion rule

DBreeze compares serialized keys lexicographically. Use DBreeze big-endian converters for integer components. Platform-endian `BitConverter` output is unsuitable for ordered keys.

`Select`, `Insert` and range methods compare encoded keys. Distinct `float` or `double` inputs can encode to the same key. Numerically equal `decimal` values with different scales can occupy different keys. Byte ranges across zero or across scales can differ from numeric ranges. For exact fixed-point keys, use checked integer units with an explicit scale and validate the reverse conversion. Build a separate index if you change the encoding. Verify it after reopening before switching readers and writers.

Before moving a database to another runtime or operating system, verify that your application reproduces the stored key bytes, particularly for large `decimal` keys. A missed lookup followed by an insert can create a duplicate.

| Type | Key bytes | To bytes | From bytes |
|:-----|----------:|:---------|:-----------|
| `byte`, `sbyte` | 1 | `To_1_byte_array()` | `To_Byte()`, `To_SByte()` |
| `char` | 2 | `To_2_byte_array()` | `To_Char()` |
| `short`, `ushort` | 2 | `To_2_bytes_array_BigEndian()` | `To_Int16_BigEndian()`, `To_UInt16_BigEndian()` |
| `int`, `uint` | 4 | `To_4_bytes_array_BigEndian()` | `To_Int32_BigEndian()`, `To_UInt32_BigEndian()` |
| `long`, `ulong` | 8 | `To_8_bytes_array_BigEndian()` | `To_Int64_BigEndian()`, `To_UInt64_BigEndian()` |
| `float` | 4 | `To_4_bytes_array_BigEndian()` | `To_Float_BigEndian()` |
| `double` | 9 | `To_9_bytes_array_BigEndian()` | `To_Double_BigEndian()` |
| `decimal` | 15 | `To_15_bytes_array_BigEndian()` | `To_Decimal_BigEndian()` |
| `DateTime` | 8 | `To_8_bytes_array()` | `To_DateTime()` |
| `Guid` | 16 | `ToByteArray()` | `new Guid(bytes)` |
| `string` / `DbUTF8` | variable | `new DbUTF8(value).GetBytes()` | `new DbUTF8(bytes).Get` |
| `DbAscii`, `DbUnicode` | variable | `.GetBytes()` | wrapper `.Get` |
| `byte[]` | variable | unchanged | unchanged |

DBreeze supports `bool` and `bool?` as values. Using either as `TKey` throws `DBreezeException` for a non-null key. For a Boolean key, use `byte` with `0` for false and `1` for true on both writes and reads. A `bool` can also be a composite key component, as in `2.ToIndex(flag)`. Use `To_1_byte_array()` and `To_Bool()` for raw Boolean conversion.

Most nullable numeric values prepend a one-byte null marker and use the correspondingly named 3/5/9/10/16-byte functions. A `bool?` value occupies one byte with three states. Null keys are invalid for writes. A non-null `E?` enum key has the same bytes and ordering as `E`. Without custom serializers, a present `E?` value also uses the exact width of `E`, including unnamed codes. A null value stays distinct from zero. Keep the same pair of process-wide byte serializers for existing custom `E?` values. Key decoding bypasses them.

### 7.2 `.ToIndex()` versus `.ToBytes()`

- `5.ToIndex(100L)` encodes the leading integer as one index byte, followed by the 8-byte `long`: 9 bytes total.
- `5.ToBytes(100L)` encodes `int` at its normal 4 bytes, followed by the 8-byte `long`: 12 bytes total.

Common built-in components are encoded directly into the result. The returned array is independent of byte-array inputs. Custom serializers run once per component in input order. The params array and boxing at the call site can still allocate.

Use `.ToIndex()` for several logical indexes in one table:

```csharp
byte[] primary = 1.ToIndex(entityId);
byte[] byCreated = 2.ToIndex(createdUtc, entityId);
byte[] byOwner = 3.ToIndex(ownerId, entityId);

tran.Insert<byte[], byte[]>("entities", primary, serializedEntity);
tran.Insert<byte[], byte[]>("entities", byCreated, primary);
tran.Insert<byte[], byte[]>("entities", byOwner, primary);
```

Range and prefix queries should fill trailing components deliberately:

```csharp
byte[] start = 2.ToIndex(fromUtc, Int64.MinValue);
byte[] stop = 2.ToIndex(toUtc, Int64.MaxValue);

foreach (var row in tran.SelectForwardFromTo<byte[], byte[]>(
    "entities", start, true, stop, true)) { }

byte[] exactDatePrefix = 2.ToIndex(dayUtc);
foreach (var row in tran.SelectForwardStartsWith<byte[], byte[]>(
    "entities", exactDatePrefix)) { }
```

Parse only with known component widths:

```csharp
byte index = key.Substring(0, 1).To_Byte();
DateTime created = key.Substring(1, 8).To_DateTime();
long id = key.Substring(9, 8).To_Int64_BigEndian();
```

`Concat`, `ConcatMany` and `DoubleArrayToByteArray` throw `ArgumentOutOfRangeException` if the result would exceed `Array.MaxLength`. Split larger arrays before encoding. Do not mutate the source collections while concatenating. Raw doubles keep all bits in native order. For sortable keys and values, non-finite `float` throws `ArgumentOutOfRangeException` and non-finite `double` throws `ArgumentException`.

Both spellings of `IndexOfStringInByteArray` return -1 for a pattern that encodes to zero bytes. Use the sign of `ByteListComparer.Compare`. `BytesAction_GoOneBitDown_NoArrayGrow_BigEndian` subtracts one from a fixed-width unsigned big-endian value and preserves its width. Zero, null and empty input have no predecessor and return null. For an exclusive upper key bound, pass `includeStopKey = false` to `SelectForwardFromTo`, especially for variable-length keys.

`MixedMurMurHash3_128_Stream` reads from the current position and leaves the stream open. For a 1% error rate use `new BloomFilter.Filter<int>(100, 0.01f, null)`. Explicit `k` must be positive. `FastRandom.Reinitialise` clears buffered bits.

Useful byte helpers include `ConcatMany`, `Substring`, `CopyInsideArrayCanGrow`, `ToBytesString`, `ToByteArrayFromHex`, and fixed-size string columns via `To_FixedSizeColumn` / `From_FixedSizeColumn`.

### 7.3 Serialized value wrappers

Use value wrappers to store a serializable `Article` as JSON or XML. This example writes both formats in one transaction, so reserve both tables before the first insert.

```csharp
using (var tran = engine.GetTransaction())
{
    tran.SynchronizeTables("articles-json", "articles-xml");
    var article = new Article();
    tran.Insert<uint, DbMJSON<Article>>("articles-json", 1U, article);
    tran.Insert<uint, DbXML<Article>>("articles-xml", 1U, article);
    tran.Commit();
}

using (var tran = engine.GetTransaction())
{
    Row<uint, DbMJSON<Article>> row =
        tran.Select<uint, DbMJSON<Article>>("articles-json", 1U);
    if (row.Exists)
    {
        Article value = row.Value.Get;
        string serialized = row.Value.SerializedObject;
    }
}
```

When trimming or publishing with Native AOT, retain the constructors, fields, accessors and conditional serialization methods of every reflected model, including nested types. Test the published app with representative stored data.

`DbXML` preserves whitespace-only strings and encodes carriage returns as character references. `DateOnly` and `TimeOnly` work as root values, array or list elements and members of concrete models, including nullable items. For polymorphic contracts with `XmlInclude`, use explicit ISO string properties with `XmlIgnore` on the typed members.

**GZip and Brotli.** Incomplete nonempty streams raise InvalidDataException. Empty input still yields null for GZip and an empty array for Brotli. Discard any partial data in a caller-supplied output stream on failure.

**Brotli files.** A bad level, decoding failure or reported cancellation leaves the destination unchanged. Allow temporary space in the output directory above 1,152 KiB when decompressing or compressing with a cancellable token. Cancellation ends before the final in-place write. An I/O error during that write can leave partial data.

**Biser binary collections.** Consume one whole element per callback or iteration. Use foreach or dispose the iterator to advance past the frame after a break. On callback failure, earlier elements remain in the destination. An absent trailing field still returns its default. Truncated fields and UInt64 overflow raise FormatException. ToTarget reports overflow with ArgumentOutOfRangeException.

**Biser unsigned fields.** Read `Add(ushort)` with `GetUShort` and `Add(ushort?)` with `GetUShort_NULL`. PROTO supports all `UInt32` keys and set members. A zero-length byte array decodes as null in the `UInt32` map and as an empty array in lists. On malformed PROTO data, discard the destination dictionary if partial results are unsuitable. Earlier completed entries remain present.

**Biser JSON.** Consume or skip one value per `GetList` or `GetDictionary` step. Empty containers yield no items. `GetJSON` returns a snapshot. To escape control characters, call `AppContext.SetSwitch("DBreeze.Biser.Json.EscapeControlCharacters", true)` at startup before first use. Check that all consumers accept escaped characters. The default writes raw controls.

**Biser JavaScript integers.** `JSAdd(ulong)` accepts 0 through 999,999,999,999,999. Larger values throw before writing a field. For full-width unsigned fields use binary `Add(ulong)` and `GetULong()` when both ends agree on that protocol.

**Biser dates.** Encoder.Add(DateTime) stores ticks without Kind. JSAdd stores rounded UTC milliseconds and caps the upper endpoint at 9999-12-31T23:59:59.999Z. JSON Default and EpochTime store the Unix epoch delta in ticks as UInt64 with whole-millisecond precision. For dates before 1970 or for JavaScript, prefer DateTimeStyle.Javascript or ISO with explicit UTC. An ISO offset at a calendar boundary can produce UTC when Local cannot represent the instant, or FormatException when neither fits.

`DbCustomSerializer<T>` uses process-wide string delegates:

```csharp
CustomSerializator.Serializator = delegate(object value)
{
    return MySerializer.SerializeToString(value);
};
CustomSerializator.Deserializator = delegate(string value, Type type)
{
    return MySerializer.DeserializeFromString(value, type);
};
```

The byte-array delegates shown during engine initialization also enable transparent custom object values. Never change any of these delegates concurrently or reinterpret already persisted bytes with an incompatible serializer.

## 8. Collections, Objects, and Nested Tables

### 8.1 Dictionaries and hash sets

Top-level overloads store a collection directly in its table. Overloads taking a master key and a table index store it below `(master key, tableIndex)`. With `withValuesRemove: true`, keys absent from the new collection are removed.

An empty string is one valid set member. Passing an empty `HashSet` with replacement enabled clears the selected set. With replacement disabled, an empty set leaves existing keys in place. Nested collection replacement uses default key equality even if the supplied collection has a custom comparer.

```csharp
long userId = 42;
var roles = new Dictionary<int, string> { { 1, "admin" }, { 2, "reader" } };
var flags = new HashSet<int> { 10, 20 };

using (var tran = engine.GetTransaction())
{
    tran.SynchronizeTables("global-roles", "users");
    tran.InsertDictionary<int, string>("global-roles", roles, true);
    tran.InsertHashSet<long, int>("users", userId, flags, 0, true);
    tran.Commit();
}

using (var tran = engine.GetTransaction())
{
    Dictionary<int, string> allRoles =
        tran.SelectDictionary<int, string>("global-roles");
    HashSet<int> userFlags = tran.SelectHashSet<long, int>("users", userId, 0);
}
```

### 8.2 Object layer

Built-in conversions work before the first engine opens. Assigning `DataTypesConvertor.TYPE_*` fields does not redirect built-in conversions or identity counters. Configure `CustomSerializator.ByteArraySerializator` and `ByteArrayDeSerializator` as a pair before first use. All engines sharing the loaded type share these delegates. A change to the serialized layout requires an application migration.

Use a consistent `TIdentity` at each `ObjectGetNewIdentity` address. The supported types are `short`, `ushort`, `int`, `uint`, `long` and `ulong`. A width mismatch with stored or pending bytes raises `InvalidOperationException` before replacing the counter. Signed and unsigned types of equal width cannot be distinguished from the stored bytes. Unsupported types fail before table creation.

`DBreezeObject<T>` stores one entity plus up to 255 index definitions in the same table. Exactly one index should be primary; secondary index keys automatically include the primary key for uniqueness.

```csharp
public sealed class User
{
    public long Id;
    public string Name;
    public DateTime CreatedUtc;
}
```

Configure the byte-array serializer to include the public fields of `User`. Keep the generated `id` for the lookup after commit. In `1.ToIndex(id)`, `1` selects the primary index and `id` selects the user.

```csharp
long id;
byte[] objectAddress;
using (var tran = engine.GetTransaction())
{
    id = tran.ObjectGetNewIdentity<long>("users");
    var user = new User { Id = id, Name = "Alice", CreatedUtc = DateTime.UtcNow };

    DBreeze.Objects.DBreezeObjectInsertResult<User> result =
        tran.ObjectInsert<User>("users", new DBreeze.Objects.DBreezeObject<User>
        {
            NewEntity = true,
            Entity = user,
            Indexes = new List<DBreeze.Objects.DBreezeIndex>
            {
                new DBreeze.Objects.DBreezeIndex(1, id) { PrimaryIndex = true },
                new DBreeze.Objects.DBreezeIndex(2, user.CreatedUtc)
            }
        });
    objectAddress = result.PtrToObject;
    tran.Commit();
}

using (var tran = engine.GetTransaction())
{
    DBreeze.Objects.DBreezeObject<User> direct =
        tran.ObjectGetByFixedAddress<User>("users", objectAddress);

    Row<byte[], byte[]> row = tran.Select<byte[], byte[]>("users", 1.ToIndex(id));
    if (row.Exists)
    {
        DBreeze.Objects.DBreezeObject<User> indexed = row.ObjectGet<User>();
    }
}
```

Use index numbers 1–255 and a non-null primary key. Use NewEntity only for known new entries. If an update moves the object to a different address, fetch a fresh wrapper before updating it again. When a primary key changes, supply all affected secondary indexes. A secondary key without a primary suffix must be unique within your application.

For update, read the wrapper, update `Entity`, rebuild its complete desired `Indexes`, then call `ObjectInsert` with `NewEntity = false`. An index with `null` value removes that secondary index. `ObjectRemove(table, primaryIndexBytes)` removes the entity and its indexes. `speedUpdate` is for deliberate large batch workflows and can grow the file.

### 8.3 Nested tables

Nested/fractal tables store table roots inside parent row values. Each root consumes a 64-byte slot (`tableIndex 0` uses bytes 0..63, index 1 uses 64..127, etc.). Prefer composite keys for new flat schemas; use nested tables when hierarchical isolation is valuable.

Nested tables use five-byte links even with a custom master `TrieSettings.POINTER_LENGTH`. Keep the original master width when reopening a raw `LTrie` file.

Valid `tableIndex` values for 64-byte slots run from 0 to 33,554,430 inclusive, subject to value size and available storage. An out-of-range write throws `ArgumentOutOfRangeException` for `tableIndex`. An out-of-range read returns a missing nested table.

Nested writes validate the encoded parent key before reserving a writer. `null` raises `KEY_CANT_BE_NULL`, including a string wrapper that encodes to `null`. A key longer than 65,535 encoded bytes raises `KEY_IS_TOO_LONG`. Earlier edits remain pending. A parent value of `null` and a zero-length encoded key remain valid.

- `InsertTable` obtains a writable nested table and creates it if required.
- `SelectTable` obtains a read-only handle without creating physical data.
- A concurrent reader opening a slot during parent replacement sees the committed parent. Reopen the handle after the replacement commits. Rolling back repeated deletions restores the original slots, including handles first opened during the write.
- The parent transaction commits nested writes. After deleting a parent or rolling back its first creation, reacquire the child with `InsertTable`. Writing through a stale handle raises `InvalidOperationException`. Rolling back a deletion restores the original open slots. After a committed deletion, reopen read handles as well.
- Close every handle you obtain. A live descendant retains its ancestor trees even if you close an intermediate handle after `Commit`. A descendant cannot extend the transaction or preserve a deleted parent row.
- Dictionary and hash set helpers close their private handles. Set the nested overwrite policy using a writable handle. Keep a handle open across calls in the same transaction to retain the tree and its setting. The policy is independent of the parent and sibling slots and expires when the transaction is disposed. For repeated reads of the same slot, open it once and use its parameterless `SelectDictionary<TKey, TValue>()` overload.

```csharp
using (var tran = engine.GetTransaction())
{
    tran.SynchronizeTables("orders");
    using (NestedTable lines = tran.InsertTable<long>("orders", orderId, 0))
    {
        lines.Insert<int, string>(1, "first line");
        lines.Insert<int, string>(2, "second line");
    }
    tran.Commit();
}

using (var tran = engine.GetTransaction())
{
    foreach (Row<long, byte[]> order in tran.SelectForward<long, byte[]>("orders"))
    {
        using (NestedTable lines = order.GetTable(0))
        {
            foreach (Row<int, string> line in lines.SelectForward<int, string>()) { }
        }
    }
}
```

#### MultiKey copies and failed inserts

`CloneMultiKeyDictionary()` and `CloneMultiKeySortedDictionary()` return copies ready for enumeration and serialization. Set `MultiKeyDictionary.ByteArraySerializator` before serializing. An `Add` rejected for a null key component leaves no empty prefix in plain, sorted or concurrent sorted typed dictionaries.

#### MultiKey loads and prefixes

`Deserialize` replaces the dictionary only after the complete sequence has been consumed and disposed. A missing decoder leaves the dictionary untouched. A null result raises `InvalidDataException`. An empty sequence clears the dictionary. Retry from the beginning with a fresh input. Schedule concurrent writers separately if the replacement must not overwrite edits made during decoding. Concurrent serialization passes a snapshot of key/value pairs to the callback outside the lock. Reference values are shared.

Use a ValueTuple with 2–16 components. A longer prefix than the key has no matches. Removing it raises `ArgumentException`, including on an empty dictionary. Passing a null array to `Remove` raises `ArgumentNullException`. Use `Clear` for the whole dictionary.

### 8.4 Deep cloning with `CloneByExpressionTree()`

Preserve the reflected fields of application types when trimming. AOT uses the same reference map and rebuilds dictionaries and sets with the source comparer. Test deep copying in the published application, including aliases and lookups by copied keys.

Use `DBreeze.Utils.DeepCopyByExpressionTrees.CloneByExpressionTree<T>()` as an extension method to detach nested application data objects:

```csharp
using System.Collections.Generic;
using DBreeze.Utils;

var original = new List<List<int>> { new List<int> { 1, 2 } };
var clone = original.CloneByExpressionTree();
clone[0].Add(3); // original[0].Count remains 2
```

For repeated cloning of application objects, measure both the first call for each type and subsequent calls. The helper caches copy delegates by runtime type.

- Recursively copies instance fields (including private/inherited fields), arrays, and structs containing references; copies basic values and reuses immutable strings. Constructors and property accessors are not invoked. `null` returns `null`.
- Normally omit `copiedReferencesDict`. To share references across related roots, pass the same dictionary with reference equality. A failed call removes its own new mappings. Assign `map[source] = replacement` to replace a mapping.
- Exact `Dictionary<TKey,TValue>` and `HashSet<T>` types keep the original comparer instance and reinsert entries when elements need deep copying. Use a stable comparer. Duplicate keys after substitution throw. Custom collections require separate checks.
- Delegates and event handlers become `null`. Use the helper for application data. Keep engines, transactions, streams and other live resource owners out of the object graph.

## 9. Text Search

DBreeze text search uses a word-aligned bitmap index and external `byte[]` document IDs.

- `containsWords`: substring-oriented indexing with configurable minimum length (default 3).
- `fullMatchWords`: exact tokens, ideal for tags.
- `TextInsert`: smart replacement of a document's searchable set.
- `TextAppend`: adds words without replacing the existing set.
- `TextRemove`: removes specified full-match words.
- `TextRemoveAll`: removes all searchable words for that document.
- `deferredIndexing: false`: index becomes available with commit; `true`: work continues in the engine background indexer.

Finish text edits and let deferred indexing complete before `DeleteTable`, `RenameTable`, `RemoveAllKeys` or `RestoreTableFromTheOtherFile`. Pending work can reserve both affected names. Release writer reservations before retrying. Stop writes and indexing on an external donor in its own engine. On reopen, check search results and `TextDefferedIndexingHasFailed` for unresolved work.

Successive edits of a document build on its pending words. The last edit selects immediate or deferred indexing for that document. `Rollback()` discards text work since the previous `Commit()`. Use synchronous indexing when the index must be available at commit. A deferred task and its document share a commit decision. Batch deferred edits in one transaction to spread the cost of journal flushes. Check `TextDefferedIndexingHasFailed` in `BackgroundTasksExternalNotifier` if words remain invisible.

TextInsert, TextAppend and TextRemove compare terms as stored in UTF-8. An unpaired UTF-16 surrogate and U+FFFD represent the same term. Word limits and suffix offsets still count UTF-16 code units. A split pair contributes U+FFFD at the cut. Use TextRemove with a full term or replace the document to rebuild its suffixes.

Synchronize the text table before mutation when the transaction writes other tables too.

```csharp
byte[] documentId = 100L.To_8_bytes_array_BigEndian();
using (var tran = engine.GetTransaction())
{
    tran.TextInsert(
        "articles-text", documentId,
        "The quick brown fox",
        "#CATEGORY_NEWS #LANG_EN",
        deferredIndexing: false,
        containsMinimalLength: 3);
    tran.Commit();
}
```

Read stored searchable tokens for selected documents:

```csharp
using (var tran = engine.GetTransaction())
{
    var ids = new HashSet<byte[]> { documentId };
    Dictionary<byte[], HashSet<string>> searchable =
        tran.TextGetDocumentsSearchables("articles-text", ids);
}
```

Compose queries with logical blocks:

```csharp
using (var tran = engine.GetTransaction())
{
    DBreeze.TextSearch.TextSearchTable text = tran.TextSearch("articles-text");
    var result = text.BlockAnd("fox dog", "")
        .And(text.BlockOr("brown black", ""))
        .And("", "#LANG_EN")
        .Exclude("", "#CATEGORY_SPORTS");

    foreach (byte[] id in result.GetDocumentIDs()) { }
}
```

An incomplete word reference, missing bitmap slot or unsupported WABI header raises `InvalidDataException`. If indexing or migration stopped during preparation, call `Rollback()` or dispose the transaction. Retrying `Commit()` on a partially applied index raises `InvalidOperationException`. Restore a consistent copy or rebuild the index from the original documents before resuming updates.

`ignoreOnEmptyParameters` skips input without terms, including an empty composite. An unmatched term still counts. `ExternalDocumentIdStart` and `ExternalDocumentIdStop` are inclusive byte keys evaluated at enumeration. Descending returns newest additions first and takes the high key as start. Reversing the direction reverses the order of addition. `NoisyQuantity` caps dictionary words per prefix. If `SearchCriteriaIsNoisy` is set, create a fresh `TextSearchTable` with a larger limit for full results. A capped subset can change after index migration.

Deferred indexing means commit completion is not a search-visibility barrier. Use `BackgroundTasksExternalNotifier` or an application-level readiness policy rather than arbitrary sleeps.

### 9.1 BM25, BM25F and hybrid RRF

Use a separate search table for each profile. Keep existing WABI indexes intact. Reference the DBreeze NuGet package on .NET 8 or later. Import DBreeze.TextBM25. The code uses C# 12 and implicit System, LINQ and collections imports.

#### Create or validate an index at startup

`TextBM25Create` establishes the definition. `TextBM25Insert` replaces one document. Each dedicated search table stores its own profile. One successful creation and commit is enough for the lifetime of that index. The engine can open before you decide to use search. Create during initialization, deployment or lazy setup before the first insert. Ordinary inserts and queries use the stored definition.

```csharp
using DBreeze;
using DBreeze.TextBM25;

using var db = new DBreezeEngine("notes-db");
const string index = "notes-bm25";
using (var setup = db.GetTransaction())
{
    setup.TextBM25Create(index, new BM25Definition());
    setup.Commit();
}
```

The default definition `new BM25Definition()` uses one field named `body` and the built-in analyzer. The explicit equivalent is `new BM25Definition { Analyzer = "Unicode1" }`.

#### Write and search in ordinary transactions

Run the following program after the setup program, in the same working directory. Opening the engine again demonstrates persistence. In a long-running application, keep the engine open and reuse it.

```csharp
using DBreeze;
using DBreeze.TextBM25;

using var db = new DBreezeEngine("notes-db");
const string index = "notes-bm25";
using (var tx = db.GetTransaction())
{
    tx.TextBM25Insert(index, new BM25Document
    {
        Id = 7, Text = new() { ["body"] = "Café in München" }
    });
    tx.Commit();
}
using var read = db.GetTransaction();
var result = read.TextBM25Search(index,
    new BM25Query { Text = "MÜNCHEN" });
Console.WriteLine(result.Items.Single().Id); // 7
```

- Calling Create again with the same definition validates the existing index. It keeps documents, pending work and the index revision. Calling it once per application startup is convenient on disk, but optional. Avoid calling it in the write loop because validation still reserves the table for writing.
- A disk index survives closing and reopening the engine. A new in-memory engine starts empty. Create the index again after discarding its table or starting a new in-memory database.
- A first insert into an uninitialized index fails with IndexNotReady. Creating and inserting in one transaction is also valid when initial data and the profile must commit together. Rolling that transaction back leaves the index uninitialized.
- A different field order, weight, analyzer or vector profile raises SchemaMismatch. Roll back the failed write. Use a fresh name and import from the original application rows to change a profile. Do not mix WABI, ordinary rows and ranked documents in one table.

#### How Unicode1 creates searchable terms

BM25 ranks documents by the terms they contain. A tokenizer turns a field or query into an ordered sequence of terms. For “pump seal pump”, the term pump occurs twice. Those repetitions affect term frequency and document length. The query uses the same analysis so that a word entered at search time can match an indexed term.

Unicode1 is built in and selected by default. It requires no language pack, dictionary, plug-in or operating-system locale setting. Both engines use the same Unicode 17.0 character and case tables. The Python connector calls the Rust implementation. Supply BM25Document.Text and BM25Query.Text. Use `BM25.Tokenize` to inspect the exact output.

```csharp
string[] terms = BM25.Tokenize("MÜNCHEN Straße Café C‑02");
Console.WriteLine(string.Join(" / ", terms));
```

A letter or a decimal digit starts a term. Combining marks stay with their base. A single dot, underscore or supported hyphen between groups stays inside a term. Other punctuation separates terms. There is no minimum word length beyond one base character.

The analyzer uses canonical normalization (NFC), full locale-independent Unicode case folding and NFC again. It maps U+2010, U+2011, U+2013 and U+2212 to the ASCII hyphen. Canonically equivalent spellings match. Accents remain significant. In particular café and cafe are distinct, as are ё and е.

| Input | Tokens in order |
|---|---|
| `MÜNCHEN Straße STRASSE` | `münchen, strasse, strasse` |
| `français CAFÉ cafe` | `français, café, cafe` |
| `Ёлка елка Київ` | `ёлка, елка, київ` |
| `C‑02 v1.2 a_b A--3` | `c-02, v1.2, a_b, a, 3` |
| `Σςσ ١٢٣ हिन्दी` | `σσσ, ١٢٣, हिन्दी` |
| `東京 北京大学` | `東京, 北京大学` |

Unicode1 recognizes characters across scripts. It does not infer a language, remove stop words, stem inflections or split compounds. Pump and pumps remain different terms. A continuous run such as 北京大学 stays one term. A query for 北京 alone does not match it. Use application tokens when word boundaries depend on a dictionary or a model.

#### Supply a custom tokenizer

Choose PretokenizedV1 to own the rules. Implement a function in the application and call it for both documents and queries. The application supplies arrays of complete, nonempty tokens. DBreeze preserves case, punctuation, order and repeated occurrences in documents. It does not call your function or store its code. Select `Analyzer = "PretokenizedV1"` when creating the table. Use BM25Document.Fields and BM25Query.Tokens. Omit the raw text inputs in this mode.

The example splits on ASCII spaces, keeps C++ intact and splits one known Chinese compound using a small dictionary rule. Its document has four tokens, including C++ twice. The query requires both C++ and 北京. Lowercase c++ would be a different token.

```csharp
using DBreeze;
using DBreeze.TextBM25;

static string[] Terms(string text)
{
    var terms = new List<string>();
    foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
    {
        if (word == "北京大学") terms.AddRange(["北京", "大学"]);
        else terms.Add(word);
    }
    return terms.ToArray();
}

using var db = new DBreezeEngine("notes-db");
const string index = "courses-v1";
using (var setup = db.GetTransaction())
{
    setup.TextBM25Create(index, new BM25Definition
    {
        Analyzer = "PretokenizedV1"
    });
    setup.Commit();
}

using (var tx = db.GetTransaction())
{
    tx.TextBM25Insert(index, new BM25Document
    {
        Id = 9, Fields = new() { ["body"] = Terms("C++ 北京大学 C++") }
    });
    tx.Commit();
}
using var read = db.GetTransaction();
var hits = read.TextBM25Search(index, new BM25Query
{
    Tokens = Terms("C++ 北京"), All = true
});
Console.WriteLine(hits.Items.Single().Id); // 9
```

Use the same tokenizer and version in every writing or querying client. DBreeze can validate the stored mode, but cannot detect changes in an external dictionary. Version the table name and rebuild from source when your rules change. A maintenance rebuild only has the indexed tokens.

#### Weight fields and combine text with vectors

For BM25F set `Fields` in a stable order. `Weight` changes the contribution of a field before saturation. `B` controls length normalization (default 0.75), `K1` controls saturation (default 1.2). `Idf` defaults to `"Positive"`. Use `"Fts5Compat"` when you need that IDF convention.

Use nonnegative `long` IDs and reserve all write tables before the first write. Each insert replaces the entire document, including metadata and coordinates. Ordinary inserts, edits and deletes do not automatically update the search table.

The following C# program uses implicit System, LINQ and threading imports. Run in an empty directory. The titles table illustrates lookup by ID. Retain the complete source elsewhere if you need to reindex it.

```csharp
using DBreeze;
using DBreeze.TextBM25;

using var db = new DBreezeEngine("manuals-db");
const string index = "manuals-bm25";
var schema = new BM25Definition
{
    Fields = [new("title", 4), new("body")],
    Metadata = new() { ["live"] = "Boolean" },
    Dimension = 2,
    Space = "demo"
};

using (var setup = db.GetTransaction())
{
    setup.TextBM25Create(index, schema);
    setup.Commit();
}

static BM25Document Manual(long id, string title,
    string body, bool live, double x, double y) => new()
{
    Id = id,
    Text = new() { ["title"] = title, ["body"] = body },
    Meta = new() { ["live"] = live },
    Vector = [x, y],
    Space = "demo"
};

BM25Document[] docs =
[
    Manual(101, "Pump seal", "Repair kit", true, 0.8, 0.6),
    Manual(102, "Motor care", "Pump guide", true, 1, 0),
    Manual(103, "Pump parts", "Pump draft", false, 1, 0)
];
using (var tx = db.GetTransaction())
{
    tx.SynchronizeTables("titles", index);
    foreach (var doc in docs)
        tx.Insert("titles", doc.Id, doc.Text["title"]);
    tx.TextBM25InsertBatch(index, docs);
    tx.Commit();
}

var q = new BM25Query
{
    Text = "pump",
    Vector = [1, 0],
    Space = "demo",
    Filter = new() { Eq = new() { ["live"] = true } },
    TextWeight = 2,
    Explain = true,
    Limit = 2
};
using (var tx = db.GetTransaction())
{
    var text = tx.TextBM25Search(index, q);
    var vector = tx.TextVectorSearch(index, q);
    var fused = tx.TextHybridRRFSearch(index, q);
    foreach (var hit in fused.Items)
    {
        var row = tx.Select<long, string>("titles", hit.Id);
        Console.WriteLine($"{hit.Id} {row.Value} {hit.Score:F6}");
    }
    if (text.Items[0].Id != 101 || vector.Items[0].Id != 102 ||
        !fused.Items.Select(x => x.Id).SequenceEqual([101L, 102L]))
        throw new Exception("Check fields, weights and filter");
}

using (var tx = db.GetTransaction())
{
    tx.SynchronizeTables("titles", index);
    var edit = Manual(102, "Drive care", "Pump guide", true, 1, 0);
    tx.Insert("titles", edit.Id, edit.Text["title"]);
    tx.TextBM25Insert(index, edit, deferredIndexing: true);
    tx.RemoveKey("titles", 103L);
    tx.TextBM25Remove(index, 103, deferredIndexing: true);
    tx.Commit();
}
if (!SpinWait.SpinUntil(() =>
{
    using var read = db.GetTransaction();
    return read.TextBM25Pending(index) == 0;
}, TimeSpan.FromSeconds(15)))
    throw new TimeoutException("Index still has pending edits");

using (var tx = db.GetTransaction())
{
    var totals = tx.TextBM25VerifySummary(index);
    if (totals.Count != 2) throw new Exception("Wrong count");
}
```

The filter excludes draft 103 before ranking. BM25F puts 101 first because the term occurs in its title. Exact cosine places 102 first. RRF adds `weight / (C + rank)` for each one-based channel rank, with zero contribution for a missing ID. Here 101 wins with `2/61 + 1/62`. The two windows default to 50, independent of the final `Limit` (10). `BM25.FuseRRF` also accepts external `RRFChannel` lists.

- `Unicode1` accepts `Text` and query `Text`. Inspect terms with `BM25.Tokenize`. For `PretokenizedV1`, supply `Fields` and query `Tokens` using the same token policy. Repetitions matter. Set `All = true` to require all terms.
- Declare metadata as `Keyword`, `Boolean` or `Int64`. Combine `Eq`, `OneOf`, `Exists` and integer `Ranges`. Use `new BM25Range(Min: 2020, Max: 2025)` for inclusive endpoints. Supply matching vector dimension and embedding space. Never compare unrelated models.
- Check `Revision`, `Candidates`, `Approximate`, `Partial` and `Reason`. Inspect `Lexical` and `Vector` for hybrid results. Enable `Explain` only when needed. Pass a `CancellationToken` in `Cancellation`.
- By default a successful commit publishes the index. With deferred writes the source can lead the index. The latest edit of an ID wins. Roll back failed writes. Release the writer before waiting, poll in new transactions with a deadline, and monitor `TextDefferedIndexingHasFailed`. A zero pending count can precede release of the name for maintenance.
- To import a stable source, read at most 1,000 rows with `SelectForward`, then `SelectForwardStartFrom` with the last key excluded. Materialize values before closing the reader. Batch documents, commit, and advance the checkpoint only after success. Resume by ID. Pause concurrent writes or reconcile their changes and deletions before switching queries.
- For an optional HNSW graph, reserve the index and a fresh empty graph table, call `TextBM25Rebuild(index, "manuals-graph")` and commit. Request `Hnsw = true`, adjust `CandidateBudget` (1,000), and keep `ExactFallback` enabled unless partial results are acceptable. For exact cosine use the default query.
- `TextBM25VerifySummary` checks indexed records without returning the full vocabulary. `TextBM25Verify` also returns per-term document counts. `TextBM25Stats` reads statistics. Rebuild regenerates derived data from stored index documents. Reconcile source rows separately. Commit maintenance writes such as `TextBM25Compact`. Set `DBreezeConfiguration.BM25SortBufferSize` in bytes before opening. The 40 MiB default applies per sort buffer and local disk work can spill to temporary files. It is not a transaction memory cap.

## 10. HNSW Vectors

Use one dedicated DBreeze table per vector index. Keep application rows in a separate table. Use vectors and queries of the same nonzero dimension. Prefer `float[]` unless you need double precision.

`VectorsInsert` validates all points before replacing any. A null point raises `ArgumentNullException`. Non-finite coordinates or inconsistent or zero dimensions raise `ArgumentException`. Queries validate on enumeration. A non-finite distance from a stored point or external `GetItem` raises `InvalidDataException`. After a graph mutation or storage failure, roll back the transaction and reapply the original table parameters, including the external loader and quantization settings.

To verify a graph, use a consistent copy, supply the original settings and fully enumerate `VectorsGetAll` with `ignoreDeleted: false`. Compare the expected IDs and coordinates with the stored representation. If a node belongs to a different external ID, restore a verified backup or rebuild the index from the original vectors.

Finish enumerating queries before clearing or replacing a vector table. `RemoveAllKeys` clears both coordinate bindings for that table. Pass the original settings on the next access, even within the same transaction. Logical clear can be rolled back. File recreation cannot.

`VectorsCount` and soft deletion share table metadata across `float[]` and `double[]`. Use the original coordinate type to access vectors. After a nonempty insert, switching coordinate types in the same transaction throws `InvalidOperationException`. Finish active iterators before switching readers. `Commit()` keeps the bindings. `Rollback()` discards them.

Keep the precision, dimension and TurboQuant seed stable for each table. Supply the original `RandomSeed` even when changing the write mode. Bind the options on the first table access in every transaction. An external `GetItem` supplies coordinates on demand, including for traversal. Fetch by ID and enumeration can return a null vector. Distance evaluation requires two nonempty arrays of equal length. Search errors inside workers can surface as `AggregateException`.

The last occurrence of each external ID wins within one `VectorsInsert` call, in order of last occurrence. The engine validates all inputs. Replacing an ID removes its obsolete local encodings. Search can traverse soft-deleted nodes. With `ignoreDeleted: false`, a deleted ID remains eligible until replaced. Avoid raw mutations of vector tables.

`VectorsInsert` and `VectorsSearchSimilar` normalize into graph-owned arrays. You can reuse the original `float[]` or `double[]` after the operation finishes. Read the stored representation with `VectorsGetByExternalId`. Allow up to 64 MiB per precision for the shared matrix cache. Active graphs may keep additional matrices.

### 10.1 Per-table parameters

```csharp
var parameters = new Transaction.VectorTableParameters<float[]>
{
    BucketSize = 100000,
    QuantityOfLogicalProcessorToCompute = 0, // automatic, about 70% of CPUs
    NeighbourSelection =
        Transaction.VectorTableParameters<float[]>.eNeighbourSelectionHeuristic
            .NeighbourSelectSimple,
    TurboQuant = new DBreeze.HNSW.TurboQuantParams
    {
        Mode = DBreeze.HNSW.eTurboQuantMode.None,
        BitWidth = 4,
        RandomSeed = 42
    }
};
```

| Parameter | Contract |
|:----------|:---------|
| `GetItem` | Optional external vector loader `Func<long,TVector>`. When used, the index can avoid internal vector storage; pass the compatible loader on every transaction that must materialize vectors. |
| `QuantityOfLogicalProcessorToCompute` | `0` selects automatic parallelism; maximum useful explicit value is normally `Environment.ProcessorCount`. |
| `BucketSize` | Default 100000; smaller values create more independently computed buckets. |
| `NeighbourSelection` | Pass the same choice on first access in every transaction. It applies to the first bucket and additions to reopened buckets. Simple is the default. Heuristic favors diverse neighbors and may cost more during construction. Opening a table leaves existing edges intact. |
| `TurboQuant.Mode` | `None` disables quantization; `MSE` optimizes reconstruction; `InnerProduct` uses the residual/QJL path for inner-product estimation. |
| `TurboQuant.BitWidth` | MSE accepts 1..8 and InnerProduct accepts 1..9. InnerProduct widths 1 and 2 both use one centroid bit plus one sign bit. Mode None disables quantization. |
| `TurboQuant.RandomSeed` | Deterministic quantizer seed. Keep it stable for a persistent table. |

Use the same vector type and compatible parameters every time a table is opened. Changing storage/quantization/heuristic assumptions after data exists can make results invalid even when compilation succeeds.

### 10.2 Insert, search, count, remove

```csharp
using (var tran = engine.GetTransaction())
{
    tran.SynchronizeTables("knowledge-vectors");
    tran.VectorsInsert("knowledge-vectors", new List<(long, float[])>
    {
        (1L, new float[] { 0.1f, 0.5f, 0.9f }),
        (2L, new float[] { 0.2f, 0.4f, 0.8f })
    }, parameters);
    tran.Commit();
}

using (var tran = engine.GetTransaction())
{
    foreach (var hit in tran.VectorsSearchSimilar(
        "knowledge-vectors",
        new float[] { 0.15f, 0.45f, 0.85f },
        quantity: 10,
        vectorTableParameters: parameters,
        ignoreDeleted: true))
    {
        Console.WriteLine(hit.externalId + ": " + hit.distance);
    }
}

using (var tran = engine.GetTransaction())
{
    tran.VectorsRemove<float[]>(
        "knowledge-vectors", new List<long> { 2L }, parameters);
    tran.Commit();
}
```

`VectorsCount<T>(..., onlyDeletedCount: false)` returns active count; `onlyDeletedCount: true` returns deleted count. Their sum is the total logical history currently represented by the index.

Graph workers see the calling transaction’s pending vector changes. Keep the public dirty-read setting unchanged. A stored external ID pointing to a missing or different node raises `InvalidDataException` during enumeration, removal or replacement.

Set a positive `BucketSize` before the first vector operation in a transaction. The first call binds it for that table and precision. A non-positive value permits reads and soft deletion, but a non-empty insert then requires a new transaction or a new binding after `Rollback()`. A batch can exceed the threshold.

For local float[] payloads use the same TurboQuant settings used to write the table. Mode.None or a non-positive BitWidth disables quantization. MSE accepts 1–8 bits and InnerProduct accepts 1–9 bits. An unknown enabled mode or excessive width raises ArgumentOutOfRangeException before accessing coordinates. A null local TurboQuant object raises ArgumentNullException. A failed initial bind can be retried with valid settings. For an already bound active object, correct the original fields.

### 10.3 Fetch by ID and enumerate all

Both APIs are lazy. `ignoreDeleted: true` is the default; `false` includes soft-deleted external IDs/vectors.

```csharp
using (var tran = engine.GetTransaction())
{
    foreach (var item in tran.VectorsGetByExternalId<float[]>(
        "knowledge-vectors", new List<long> { 1L, 2L }, parameters,
        ignoreDeleted: false))
    {
        long id = item.Item1;
        float[] vector = item.Item2;
    }

    foreach (var item in tran.VectorsGetAll<float[]>(
        "knowledge-vectors", parameters, ignoreDeleted: true))
    {
        long id = item.Item1;
        float[] vector = item.Item2;
    }
}
```

The same flat `IEnumerable<(long,TVector)>` contract applies to `double[]`:

```csharp
using (var tran = engine.GetTransaction())
{
    foreach (var item in tran.VectorsGetAll<double[]>(
        "double-vectors", doubleParameters, ignoreDeleted: false))
    {
        long id = item.Item1;
        double[] vector = item.Item2;
    }
}
```

Finish enumeration before disposing the transaction. Early `break` inside `foreach` is safe because the enumerator releases its read lock.

## 11. Synchronized Engine Resources

`engine.Resources` is an engine-owned in-memory dictionary synchronized with an internal DBreeze table. It can be called inside or outside user transactions and does not need to be listed in `SynchronizeTables`.

```csharp
engine.Resources.Insert<string>("AppConfig_Theme", "Dark");
string theme = engine.Resources.Select<string>("AppConfig_Theme");
foreach (var item in engine.Resources.SelectStartsWith<string>("AppConfig_")) { }
engine.Resources.Remove("AppConfig_Theme");
```

- Use Resources for small shared state and configuration.
- Resources copies value buffers passed to `Insert` and returned by reads. You can modify a `byte[]` after insertion or after receiving it from a read.
- `SelectStartsWith` streams matching resources. Finish enumeration before closing the engine. A pending iteration throws `ObjectDisposedException` on its next `MoveNext()` after closure. Values already returned remain usable. Concurrent writes can affect a running enumeration.
- Prefix reads enumerate persisted names and honor in-memory overrides. After a write to storage the cursor resumes strictly beyond its last key in the original direction. Names held only in memory require a point or batch read.
- A value conversion failure in point, batch or prefix reads raises `DBreezeException`. Inspect `InnerException` for the conversion error.
- `Remove(IList<string>)` prepares all keys before deleting and commits the batch together.

For standalone DbReaderWriterLock usage, coordinate shutdown with active and waiting callers. If `Dispose` throws `SynchronizationLockException`, complete the outstanding lock activity and retry. The wrapper serializes concurrent disposal attempts.

## 12. High-Load Checklist

- For `SpeedStatistic`, use separate names for independent intervals. Calls to `StartCounter` with the same name share one interval.

- One long-lived engine per physical database; many short transactions.
- One state-changing transaction per managed thread; async work outside transaction scope.
- Reserve the complete multi-table write set once with `SynchronizeTables`; for read–modify–write, reserve before reading even one table.
- Keep `NotifyAhead_WhenWriteTablePossibleDeadlock = true`.
- Use ordered composite keys and bounded/prefix traversal instead of table scans.
- Enumerate lazy results inside the transaction; dispose nested/vector enumerators early.
- Generate or pre-sort large mutation batches by ascending serialized key whenever semantics allow; use direct CRUD for an already ordered stream.
- Use `RandomKeySorter` for random/mixed batches or same-key coalescing; explicitly flush to bound memory, and do not add RKS overhead to an already ordered stream without a reason.
- Treat `Technical_SetTable_OverwriteIsNotAllowed` as a measured update speed/file-size trade-off, not as a general-purpose default.
- Use `ValuesLazyLoadingIsOn = true` when many values are skipped, `false` when nearly all are consumed.
- Keep serializer, text encryption, and vector table parameters stable as persistent format contracts.
- Treat `RemoveAllKeys(..., true)`, `Scheme.DeleteTable`, table replacement, restore, and text-table swaps as coordinated maintenance.
- Store durable business IDs, not DBreeze physical pointers, as external identifiers.
- Log full exception chains plus `DBisOperableReason`; never continue after failed startup recovery.
