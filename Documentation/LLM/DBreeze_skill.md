# DBreeze for LLM Agents (v1.142.2026.1016)

Standalone, high-density usage reference. The API snapshot contains **79 public `Transaction` methods** (71 core/text methods plus 8 vector methods) and **6 public `Scheme` methods**.

Quick map: [engine initialization](#2-engine-initialization-and-lifetime) · [transaction rules](#3-transaction-lifetime-threading-and-locking) · [exact API index](#4-exact-public-transaction-api-79-methods) · [ordered bulk mutations](#55-ordered-bulk-insert-update-and-delete) · [Scheme](#6-scheme-api-6-methods) · [deep cloning](#84-deep-cloning-with-clonebyexpressiontree) · [text search](#9-text-search) · [vectors](#10-hnsw-vectors-net472--net6func) · [high-load checklist](#12-high-load-checklist)

Common namespaces:

```csharp
using DBreeze;
using DBreeze.DataTypes;
using DBreeze.Utils;
using DBreeze.Transactions;
```

## 1. Runtime and Target Notes

The [1.144 source tree](okf/modern-targets.md) builds net8.0 and net11.0 from shared sources. In the local package NuGet selects net8.0 for .NET 8 and 10 and net11.0 for .NET 11. When changing runtime, compare stored decimal key bytes before writing. Older DBreeze builds on .NET 11 can encode even 1m differently. Rare large keys written on .NET 10 can differ from .NET 8 and 11. A missed lookup followed by Insert can create a duplicate. With 1.144 on .NET 8 and 11, the two DBreeze double encodings for the finite limits now decode to double.MinValue and double.MaxValue. The original 1.143 on .NET 8 returned infinities for those bytes.

Target Windows, Linux, macOS, Android and iOS. Check the [tested .NET 8 configurations](okf/net8-audit/platforms.md) before deployment. Test the published Release app on the target OS with its actual trimming and AOT settings. Windows file identities are optional and specific to Windows.

DBreeze is an embedded key/value database. Tables are created automatically on the first write; there is no create-table migration step. Keys are ordered lexicographically as bytes, transactions provide ACID writes, and one engine coordinates concurrent transactions.

| Target family | Core, objects, nested tables, text | HNSW vector API |
|:--------------|:-----------------------------------|:----------------|
| .NET Framework 3.5 / 4.0 and Portable | Yes | No |
| .NET Framework 4.7.2 | Yes | Yes |
| Projects compiled with `NET6FUNC` (including current Net11/Net8/Net6/NetStandard 2.1/NetCoreApp builds) | Yes | Yes |

Keep general examples compatible with older C# syntax. Tuple-based vector examples require a target/compiler that exposes the vector API.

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

// First matching pattern wins. Avoid overlapping patterns because Dictionary
// enumeration order is not a portable precedence contract on old frameworks.
configuration.AlternativeTablesLocations.Add("cache_*", String.Empty); // memory
configuration.AlternativeTablesLocations.Add("archive_*", @"F:\DBreezeArchive");

var engine = new DBreezeEngine(configuration);
```

Configuration reference:

| Setting | Default / contract |
|:--------|:-------------------|
| `DBreezeDataFolderName` | Required for DISK. [DBreeze.Net8](okf/net8-audit/findings/N023-placement.md) keeps the folder spelling and Storage fixed from initialization through final shutdown. A change throws InvalidOperationException. Use one configuration per active backup. |
| `Storage` | DISK by default. Choose MEMORY or RemoteInstance before initialization. DBreezeRemoteEngine starts on first Scheme or GetTransaction. After failed startup, reuse the configuration with a new engine. In a disk database, reapply MEMORY rules on restart. Table names persist, rows do not. |
| `AlternativeTablesLocations` | Public dictionary. First enumerated match wins. An empty folder selects memory. In the [audited .NET 8 build](okf/net8-audit/findings/N023-placement.md) the first successful open binds the location even after idle close. [Journal recovery](okf/net8-audit/findings/N023-placement.md#-4293-размещение-после-восстановления) counts as that first open for user files it finalizes. Use a separate folder per independent schema. Reproduce the same ordered rules on restart. A changed rule can redirect an existing name to another database’s file. For local DISK, include [VerifiedDiskPlacement](../../DBreeze.Net8.Tests/VerifiedDiskPlacement.cs) in your application to compare the main folder and ordered rules against an independent deployment baseline before startup and journal recovery. It cannot identify file contents or physical aliases. For a [new disk table](okf/net8-audit/findings/N024-table-creation.md), an occupied file number now causes DBreezeException with an inner IOException. Verify ownership before retrying in a new transaction. Audited .NET 8 validates masks and destinations before opening the database and checks rules encountered in later lookups. The public Dictionary does not validate at Add time. Never edit it concurrently. To publish new rules, use Interlocked.Exchange on the field with a complete dictionary and keep both instances immutable. Startup validation and recovery share an ordered snapshot. Rename uses a snapshot if the source is unbound. For a bound source, only the destination needs resolution. Ordinary MEMORY without backup rejects disk rules at startup or first use. [Relative local disk rules](okf/net8-audit/findings/N023-placement.md#-42911-рабочая-папка-клиента-для-локальных-таблиц) use the process working directory at engine initialization, including a remote client at first use and MEMORY with active backup. Use stable absolute paths across restarts. For [remote journal recovery](okf/net8-audit/findings/N023-journal-files.md#-42912-локальная-таблица-при-восстановлении-удалённого-журнала), use the updated .NET 8 client for both commit and recovery. New decisions include dbreezeClientFiles. Restore original client paths and all three local files before retrying. Older decisions lack this information. Complete pending recovery before switching to 1.138. |
| `Backup` | Non-null but inactive until `BackupFolderName` is successfully configured. |
| `NotifyAhead_WhenWriteTablePossibleDeadlock` | `true`; detects a likely unreserved second write table early. Keep enabled. |
| `TextSearchConfig` | Text index block sizing and optional encryptor. |
| `VectorLayerConfig.Dense` | Legacy/global vector density setting, clamped internally to 50..5000. Current HNSW calls are primarily configured per table. |
| `RICommunicator` | Required for `RemoteInstance`. [DBreeze.Net8](okf/net8-audit/findings/N017-remote-binding.md) binds the adapter at lazy initialization. Existing transactions and recovery stay on that adapter. Replacing or clearing the field causes the next GetTransaction to throw DBreezeException. Restore the original instance or use a new engine. Keep the adapter attached to one database. |

### 2.3 Disk, memory, and mixed placement

The audited .NET 8 [table creation](okf/net8-audit/findings/N024-table-creation.md) publishes a new name only after the store opens and its root is read. A failed open can consume a file number. Fix the cause and retry with a new transaction. If a remote schema commit lost its acknowledgement, reopen the engine and check the name and data first.

The audited .NET 8 [committed read cache](okf/net8-audit/findings/N124-nested-cache.md) allocates lookup structures on demand. A single admission slot fits in the cache object. Its 2 KiB front reservation is a budget estimate. Use allocation and live heap measurements for sizing.

In .NET 8, [MEMORY growth](okf/net8-audit/findings/memory-insert.md) keeps logical record offsets across page boundaries. Use the link returned by the API. Do not derive it from a page number or assume that a link survives record relocation or table recreation.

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
// engine.Scheme.GetTablePathFromTableName("mem_sessions") returns "MEMORY"
```

Pattern syntax used by `AlternativeTablesLocations` and `SynchronizeTables`:

| Pattern | Meaning |
|:--------|:--------|
| `Items*` | `Items` followed by one or more arbitrary characters; the suffix after `*` is ignored. |
| `Items$` | `Items` followed by one or more non-`/` characters. |
| `Items#/Pictures` | `Items`, one or more non-`/` characters, `/Pictures`. |

Do not depend on overlapping patterns. Use exact, disjoint prefixes wherever possible.

### 2.4 Table names

Literal table names must be non-empty and may not contain DBreeze-reserved characters `*`, `#`, `$`, `@`, `\`, `^`, `~`, or `´`. `/` is allowed and is commonly used for hierarchical table names. Pattern characters belong only in synchronization/configuration patterns.

The [audited .NET 8 engine](okf/net8-audit/findings/N023-placement.md#-4292-имена-таблиц-и-utf-8) requires well-formed UTF-16 in table names and listing prefixes. Do not truncate a name between surrogate halves. Older versions could map an unpaired surrogate to U+FFFD. Enumerate existing names with `db.Scheme.GetUserTableNamesStartingWith("")` and use the exact returned spelling.

Current versions safely escape XML text characters in transaction-journal payloads. For compatibility with old NetStandard/Net8 and old Framework journal readers, keep names XML-safe as well: avoid `&`, `<`, `>`, CR, LF, and TAB. This is a legacy cross-binary compatibility recommendation, not a current-to-current limitation.

In [audited .NET 8](okf/net8-audit/findings/N002-journal-stores.md), the built-in local disk transaction journal records D (disk) or M (memory) for each participating table in an optional dbreezeStores attribute. When opening a database with a pending decision, use the same storage mapping and a consistent set of files from every participating directory. If a required disk table is missing, startup fails and preserves the decision for retry. A legacy decision may still omit a complete file set for a previously moved donor. Older readers ignore the attribute. Keep the original recovery copy intact.

### 2.5 Incremental backup and restore

Enabling `BackupFolderName` records incremental physical changes and adds write cost. In the audited .NET 8 build a relative archive folder is resolved at construction or assignment. The property retains the original text. Each StartRestoration resolves both paths once. Property changes made in OnRestore apply to the next call. Overlapping calls on one restorer throw InvalidOperationException. Start from an empty database or preserve an initial full snapshot, then retain ordered `dbreeze_ibp_*` files.

For a [physical copy with its original still available](okf/net8-audit/findings/N023-registration.md#-42919-сверка-копии-с-закрытым-оригиналом), keep both locations offline and use target.RegisterCopyOf(source) or target.RegisterCopyOf(source, backup) with the updated RegisteredDiskPlacement.cs. Supply independently known VerifiedDiskPlacement objects. The helper checks the bytes of relocated files, including rollback files, before registering the destination. It accepts a legacy source without a registration. It rejects storage mode changes. When the main folder changes, use separate table paths. On Windows the updated helper also [checks physical file identities](okf/net8-audit/findings/N023-registration.md#-42919-независимые-файлы-копии) across both sets, including unchanged files in a partial move. On Windows, RegisterCopyOf and RegisterMovedFileSet require FILE_ID_INFO and [one hard link per destination file](okf/net8-audit/findings/N023-registration.md#-42924-файл-копии-с-дополнительным-именем-на-windows), including unchanged files in a partial move. Rebuild the application with the updated RegisteredDiskPlacement.cs. On other platforms verify physical independence separately. It does not copy files or establish ownership. Use independent files for a separate database. Never fall back automatically to a less strict operation after a mismatch.

Before [offline registration or a move](okf/net8-audit/findings/N023-registration.md#-42918-регистрация-неполного-переноса), finish recovery at the original location, stop all clients and verify a consistent copy. Recompile the application with the updated RegisteredDiskPlacement.cs. Register and ReplaceRegistration check every disk table at its proposed location, including both rollback files and a clean rollback pointer. On Windows, [use independent files](okf/net8-audit/findings/N023-registration.md#-42925-общий-файл-при-регистрации-старой-базы-на-windows) with one hard link each. Register and ReplaceRegistration enforce this for all checked files. Unregister checks the schema and journal sets only. [Offline registration](okf/net8-audit/findings/N023-registration.md#-42922-ресурсы-и-очередь-при-регистрации-закрытой-базы) also requires a complete, clean set for _DBreezeResources and _DBreezeTextIndexer whenever any member exists. A whole set may be absent before first startup. For two independent copies use RegisterCopyOf with the closed original. For a [physical move](okf/net8-audit/findings/N023-registration.md#-42923-проверка-переноса-без-доступа-к-исходной-папке) that retires the original, use the paired build. Save original.CaptureClosedFileSet() separately with the approved settings after clean shutdown. Keep all clients stopped. Move all files unchanged, then call moved.RegisterMovedFileSet(original, snapshot) before OpenRegistered. Pass the original backup settings as a third argument to continue an archive. Each side reads the full set. Never recapture on an unverified destination. A missing former Restore donor still listed in the schema also stops registration. Resolve it before the move. [ReplaceRegistration](okf/net8-audit/findings/N023-registration.md#-42921-режим-таблицы-при-смене-регистрации) requires each existing table to stay in its previous storage mode. Changing rule order can switch a table between disk and memory and cause InvalidDataException. Check the first matching rule. To change storage mode deliberately, copy rows to a separate table while the original is still available. Initial registration requires an independent placement check. A complete file set alone cannot establish provenance.

For a new local DISK database, call [VerifiedDiskPlacement.CreateRegistered](okf/net8-audit/findings/N023-registration.md#-429-создание-зарегистрированной-базы) once at provisioning time with an unused main directory. It stages the registered schema and empty journal beside that directory and renames the closed set into place. An existing directory causes an IOException. Start the application with OpenRegistered. Never call CreateRegistered as a fallback after an open failure.

For a local DISK database already registered offline, use [VerifiedDiskPlacement.OpenRegistered](okf/net8-audit/findings/N023-registration.md#-4297-обязательная-регистрация-при-запуске) if the application requires registration. It requires existing schema and journal files with their rollback companions. A missing registration stops startup before the journal opens. Use the paired .NET 8 source helper and DLL. Older DLLs throw MissingMethodException on this call. Do not retry with ordinary Open automatically. A matching registration cannot establish snapshot freshness.

With [the updated .NET 8 build](okf/net8-audit/findings/N023-registration.md#-4298-файлы-существующей-таблицы-при-openregistered), OpenRegistered requires an existing disk table to have a complete root and both rollback files when opened. On Windows, OpenRegistered and OpenPinned require [one hard link per file](okf/net8-audit/findings/N023-registration.md#-42927-общий-файл-после-регистрации-базы-на-windows) when opening existing tables. Keep independent copies of the data and both rollback files. When opening an existing table, OpenRegistered and OpenPinned reject a [partial rollback marker](okf/net8-audit/findings/N002-recovery.md#-4161-неполный-указатель-отката-при-openregistered) of 1–7 bytes unless the journal has already committed the participant. For [resources and the deferred text queue](okf/net8-audit/findings/N023-registration.md#-42928-неполный-указатель-ресурсов-или-очереди-до-обработки-журнала), a short marker stops strict startup before finalizing journal participants unless the decision includes the affected queue. Resources never participate. An empty marker remains valid. For a pending rollback the [entire active log](okf/net8-audit/findings/N002-recovery.md#-4162-неполные-данные-отката-при-openregistered) must be readable, with every record inside the table file. If opening fails, recover a consistent copy. At startup [OpenRegistered checks resource and WABI queue files](okf/net8-audit/findings/N023-registration.md#-42926-неполные-файлы-ресурсов-и-очереди-при-openregistered) before journal recovery. Restore a consistent set if a member is missing. A wholly absent set permits first-time creation. Use OpenPinned with a version 4 reference to detect loss of the entire set. Journal recovery checks these files before finalizing any participant. After a successful internal restore, the same engine can reuse the donor name if its path is free. After restart the missing donor files are indistinguishable from a missing volume. Access to that name fails. Check the application maintenance log before deciding how to handle the donor.

For a registered Windows database with a stable table set, [reference version 2](okf/net8-audit/findings/N023-registration.md#-42910-проверка-файлов-отката-на-windows) covers the schema and local table files including .rol and .rhp. Update VerifiedDiskPlacement.cs and DBreeze.Net8 together. During maintenance, verify all folders independently before opening the database. Use VerifiedDiskPlacement.CaptureWindowsFileSetWithRollback on an idle OpenRegistered engine, save the 105 bytes outside the database and pass them to OpenPinned. Review changes before explicitly replacing the reference. Version 2 excludes the journal identity and in-place changes. On a registered local database, [journal cleanup](okf/net8-audit/findings/N023-registration.md#-42916-очистка-журнала-зарегистрированной-базы) keeps the three files open and commits an empty root before trimming. An empty journal up to 10 MiB can retain its unused tail across restarts. OpenRegistered and OpenPinned still require all three files. If one is missing, recover a consistent copy of the database.

For a registered Windows database with FILE_ID_INFO and a stable table set, [reference version 4](okf/net8-audit/findings/N023-registration.md#-42920-ресурсы-и-очередь-при-запуске-openpinned) adds resources and the deferred indexing queue including both rollback files. With the paired VerifiedDiskPlacement.cs and DBreeze.Net8 DLL, call VerifiedDiskPlacement.CaptureWindowsFileSetWithSystemTables during verified, idle maintenance under OpenRegistered. Store the 321 bytes outside the database. Supply them to OpenPinned on each start. Reference versions 1–3 keep their previous coverage. Never regenerate a failed reference automatically. Earlier DLLs cannot open version 4.

For a registered database on Windows with FILE_ID_INFO, [reference version 3](okf/net8-audit/findings/N023-registration.md#-42917-журнал-другой-копии-при-восстановлении) adds the transaction journal and its two rollback files. Use the paired VerifiedDiskPlacement.cs and DBreeze.Net8 DLL. After independently verifying a consistent set, call VerifiedDiskPlacement.CaptureWindowsFileSetWithJournal on an idle OpenRegistered engine during maintenance. Save the 177 bytes outside the database. Start the application with OpenPinned and that reference. If startup fails, investigate before any other open. Never refresh the reference automatically. Earlier releases can recreate the journal even when reading data. The check cannot detect an older image written into the same files or establish which copy is current.

On Windows with FILE_ID_INFO and a stable set of tables, [OpenPinned](okf/net8-audit/findings/N023-registration.md#-4299-проверка-файлов-windows-перед-восстановлением) can also check an independent 57-byte reference before journal recovery. During maintenance, use VerifiedDiskPlacement.CaptureWindowsFileSet on a verified, idle OpenRegistered engine. Store the bytes outside the database. Call expected.OpenPinned(main, rules, bytes) on subsequent starts. File copies, schema changes, renames and recreations may require explicit reapproval. Do not refresh the reference automatically. Version 1 excludes in-place changes and rollback file identities.

[OpenPinned after startup](okf/net8-audit/findings/N023-registration.md#-42913-замена-файлов-после-openpinned) checks the actual handles of existing, approved disk tables before rollback on first open and on reopen. A different file at a checked path causes the operation to fail even if its contents match. DBreeze also checks paths before deleting or renaming a table and before capturing a new reference. Keep other processes from moving files during maintenance. Successful restores and table recreation update the running engine only. Resolve any consumed donor name and verify changes before saving a new reference. [New disk tables](okf/net8-audit/findings/N023-registration.md#-42914-новые-таблицы-в-открытом-сеансе-openpinned) are tracked from creation, including through renames. Save the verified updated reference explicitly before the next start. [Recycling large inactive rollback files](okf/net8-audit/findings/N023-registration.md#-42915-очистка-большого-файла-отката-при-проверке-размещения) preserves their identities on registered local databases even across ordinary opens. A rejected placement can still require schema recovery. Older DLLs can replace rollback files. Standalone StorageLayer opens of _DBreezeSchema and _DBreezeTranJrnl leave optional cleanup to the engine.

When continuing an incremental backup across [offline placement registration](okf/net8-audit/findings/N023-registration.md#-4295-регистрация-путей-при-инкрементальном-архивировании), use Register(backup), ReplaceRegistration(previous, backup) or Unregister(backup) with the existing absolute archive folder and original interval. Calls without Backup omit the physical schema changes. Start a new chain from a verified full snapshot after an omission. Reapprove a restored copy separately, keeping its writes out of the source archive.

Close the engine before restoring. Use a dedicated empty folder for a full restore or the matching base copy for an incremental restore. Table numbers can overlap across databases. BackupRestorer writes numbered files to one destination. Before opening the copy, match its placement to the restored files. Reusing the original alternative folders can direct writes back to the source. See [restore paths](okf/net8-audit/findings/N023-placement.md#-4291-папки-архива-и-восстановления). [Backup resets](okf/net8-audit/findings/N022-remote-storage.md) now include the displaced RemoteInstance table and exclude MEMORY. Earlier archives keep their original commands. The 1.138 reader leaves files behind on reset.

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

The restorer writes all recovered physical file numbers into one selected destination. With alternative table locations, restore into a staging/main folder, recover the scheme, and while every engine is stopped move each data/`.rol`/`.rhp` triplet to its configured alternative folder. The restorer operates on physical file numbers, not logical table names.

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

The [audited .NET 8 client](okf/net8-audit/findings/N023-registration.md#-4296-локальная-регистрация-и-remoteinstance) rejects a schema with registered local disk placement when DBreezeRemoteEngine first initializes. Use the approved local configuration. For an intentional offline migration, verify every server-side table location and remove the registration on the closed copy before remote use. Removing the registration does not copy files. Older clients ignore this condition even with an updated server.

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

With the [.NET 8 placement fix](okf/net8-audit/findings/N022-remote-storage.md), creating or deleting a remote or in-memory table leaves matching client-side table files untouched. A nonempty alternative folder still selects local disk. Keep placement rules stable. Older DLLs can delete local files with the same names. Remote `Scheme.DeleteTable` removes the name and releases the engine's open handle. It leaves the server files in place. Do not rely on it to reclaim space.

For a .NET 8 server with DBreeze 1.143 or the current handler, include [RemoteTableConnections.cs](../../DBreeze.Net8.Tests/RemoteTableConnections.cs) in your server project to release outstanding opens on disconnect. Keep one host per database root. Call `host.Connect()` once per transport connection and use that object's `ParseProtocol` for every request. Dispose the connection when the transport ends, including a failed reply, and start fresh on reconnect. Stop the host only after serving all connections. Delete requires exactly one open. Replacing the DLL alone does not provide a disconnect notification. See the [server example](okf/net8-audit/findings/N168-remote-ownership.md).

With the [.NET 8 remote close fix](okf/net8-audit/findings/N168-remote-ownership.md), a failed remote close during DeleteTable or RenameTable raises DBreezeException before changing the schema. An idle close failure can make the engine inoperable. Remote v1 uses a shared file ID. A lost Open reply or an undelivered Close may leave a server handle outstanding. Never automatically replay ambiguous Open, Close or Delete requests. Server 1.138 can close a file still needed by another reader.

The [audited .NET 8 remote client](okf/net8-audit/findings/N079-remote-read.md) validates received file lengths before updating its local state. A read advances the position by the number of bytes accepted, including short reads. An exception while validating a write response leaves the last accepted local length and position in place. Check the operation outcome using the existing recovery procedure before retrying.

Secure, authenticate, frame and serialize transport calls outside DBreeze. `RestoreTableFromTheOtherFile` is not supported by the current remote storage implementation.

### 2.8 Operability and diagnostics

| Engine member | Use |
|:--------------|:----|
| `DBisOperable` | `false` after a fatal engine/storage error or disposal. |
| `DBisOperableReason` | Short reason associated with the non-operable state. Log it together with the full exception. |
| `Disposed` | Thread-safe disposal state. |
| `BackgroundTasksExternalNotifier` | Lightweight callback for background events; invoked through the thread pool. Do not block or throw. |
| `Diagnostic_GetActiveTransactionsState()` | Snapshot of active transaction/write-reservation state for diagnostics. |
| `Resources` | Engine-owned synchronized memory/disk resource dictionary. |

In [audited DBreeze.Net8](okf/net8-audit/findings/N096-exception-factory.md), inspect DBreezeException.InnerException for the original cause. A write reservation failure returns DBreezeException even when the table name contains braces. Avoid matching exact exception messages.

Never suppress an initialization/recovery exception and open another engine on the same files. Fix or restore the files first.

[DBreeze.Net8 disk journal recovery](okf/net8-audit/findings/N154-empty-file.md) checks participant roots before finalizing a pending commit. A short file or a missing file with a remaining .rol or .rhp stops startup. Verify backups before opening them. A whole missing file set in an existing folder can also represent a transferred legacy donor and is skipped. Startup success cannot establish backup completeness. Ordinary opens can still create an empty table.

[DBreeze.Net8 remote recovery](okf/net8-audit/findings/N002-recovery.md) checks every remote participant before finalizing a pending decision. Upgrade the recovering client first. Upgrade both ends to avoid creating empty files during checks. Custom transports must pass commands 13 and 14 or respond with byte 255 to the two-byte query [1, 13] if unsupported. On failure preserve the original files and retry with a consistent copy under exclusive access.

With [MEMORY mapped by a table rule](okf/net8-audit/findings/N124-memory-rule.md), committed point reads can reuse the same node cache as engine-wide MEMORY. The cache shares the configuration budget. Account for retained nodes separately from per-request allocations when sizing many short-lived tables.

For an existing local disk database, [register independently verified placement](okf/net8-audit/findings/N023-registration.md) during offline maintenance if a later deployment might redirect a table. The audited .NET 8 engine checks registered paths and rule order before journal recovery and retains the checked settings until disposal. Use ReplaceRegistration after a verified offline move. Older readers ignore the record. Keep an independent check of the main database folder.

For [local multi-table recovery](okf/net8-audit/findings/N023-journal-files.md) in audited DBreeze.Net8, keep file numbers and placement relative to the main folder unchanged until recovery finishes. A new journal decision records these locations. If startup reports a mismatch, restore the original layout and retry with the updated reader. Older decisions and ordinary opens still need independent placement verification.

On [an unconfirmed remote Commit](okf/net8-audit/findings/N169-remote-commit.md), dispose the failed engine and reopen the same database with the fixed version. A lost reply can follow a successful write. Store the operation ID and its result in the same durable transaction as the change. Check that ID under the same table reservations before retrying. Avoid 1.138 for the first recovery of an interrupted multi-table commit.

With the [.NET 8 journal fix](okf/net8-audit/findings/N068-remote-journal.md), an additional TransactionsJournal on an initialized remote engine uses the engine's active journal. Keep the engine alive and the communicator unchanged. Each instance has its own logical numbers. [FinishTransaction](okf/net8-audit/findings/N070-journal-finish.md) rejects concurrent completion and late additions for the same group. A retry in that instance resumes at the first participant that threw. Make that participant safe to retry. The callback progress is in memory only. Use Transaction.Commit for ordinary application writes.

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
- In the updated .NET 8 coordinator, a conflicting writer can wait through the previous transaction’s table cleanup. Keep the `using` scope short even after `Commit()`. DBreeze.Net8 1.143 can lose a write during concurrent handoff. On that version serialize writers to the same table through disposal.
- `Rollback()` explicitly reverts changes since the last successful `Commit()` and keeps the transaction usable.
- A transaction may execute several modify/commit cycles.
- Only one transaction may be active per engine and managed thread. A second `GetTransaction()` throws `DBreezeException` with `NESTED TRANSACTIONS ARE NOT ALLOWED`, before acquiring locks, and leaves the first transaction usable. `Commit()` and `Rollback()` keep the transaction active; dispose it before opening the next one. Forgotten transactions are no longer automatically replaced.
- In the audited .NET 8 build, forced termination after a failed write reservation ends the transaction. Dispose it before retrying. Reusing the terminated object for table access, commit or rollback raises `DBreezeException`. A late `Dispose()` cannot unregister its successor. A session lock lasts through disposal.

### 3.2 Thread affinity and async

A transaction records `ManagedThreadId`. Assigning a different number does not transfer ownership in the audited .NET 8 build. State-changing operations (`Insert`, remove, commit, rollback, vector/text writes, etc.) must execute on that owner thread. Prefer one transaction per worker thread. Read APIs have limited support for parallel reads from one transaction, but separate read transactions are simpler and safer.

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

The audited .NET 8 build validates session patterns before waiting. Use `SHARED` or `EXCLUSIVE` and the same pattern syntax as `SynchronizeTables`. A null element, empty pattern, malformed `#` segment or unknown lock type fails on the calling thread.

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
- `SynchronizeTables(...)` atomically reserves the complete future write set inside a transaction and prevents opposite table-acquisition order from deadlocking. In the audited .NET 8 build, the group stays reserved until cleanup of all its trees has finished. Writers outside the group can proceed if they have no other conflicts.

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

In the audited .NET 8 working tree, `NestedTable.SelectDirect` uses the child table's own `ValuesLazyLoadingIsOn` setting. With `false`, the result retains the value read during the call. With `true`, an in-place update before first access can change the value you observe. `Transaction.SelectDirect` always materializes the value. Read [the timing examples](okf/net8-audit/findings/N018-direct-reads.md) when upgrading from 1.143.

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

In the current .NET 8 source, a new lookup on a live existing NestedTable refreshes its read root after another writer commits. Rollback of a parent expansion restores the addresses of slots that existed before the expansion, including handles first opened after the move. You can continue writing through those handles in the same transaction. Reacquire the parent by key after a move before opening a child from a parent Row. Reopen missing slots after creation. Do not reuse a child after deleting its parent. When [ChangeKey replaces another parent](okf/net8-audit/findings/N099-change-key.md#-4561-замена-родителя-с-открытой-вложенной-таблицей), open source slots move with it. Stop writing through the old destination handle. Reopen the destination after Commit. Rollback restores both original parents and their existing slots.

In the current .NET 8 source, disk-backed user tables with Backup disabled flush random updates when more than 500 pending ranges remain or submitted writes reach 3,000,000 bytes. Repeated updates can stay buffered until Commit. Handle I/O errors at Commit as well as during writes. Direct StorageLayer clients, Backup, MEMORY and RemoteInstance retain their previous flush rules.

In MEMORY, budget for the original bytes of overwritten ranges and their index until Commit or Rollback. Multiple writes to the same byte in one transaction preserve its original value once.

In the current .NET 8 source, a fresh scoped lookup after `RemoveAllKeys(table, true)` sees the recreated empty store until commit. Reacquire references after recreation. Rollback cannot recover the old file. A logical clear (`false`) preserves committed visibility until commit. A writer can keep using ordinary `Select` after commit, including for subsequent draft edits. A lazy value can observe an in-place update made after selection. Read or copy the required bytes before depending on an earlier value.

Advanced modifiers:

- `ReadVisibilityScopeModifier_GenerateNewTableForRead = true` forces a fresh read table for the next visibility-scope request instead of reusing the cached read table.
- `ReadVisibilityScopeModifier_DirtyRead = true` only applies with the previous flag and may include uncommitted changes visible at the moment of the request.

Keep both defaults unless implementing a deliberate visibility algorithm.

## 4. Exact Public `Transaction` API (79 Methods)

The following declarations are the canonical current signatures. `Dispose` is included in the count; constructors are internal. Parameter names are shown because named arguments are common in DBreeze code.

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

### 4.11 Vectors (8; NET472 / `NET6FUNC` only)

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

Public transaction state (not part of the 79-method count):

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

Use a link from `Insert` or `Row.LinkToValue` for the same table. In the audited .NET 8 working tree, empty links, offsets in the reserved root and offsets outside the positive Int64 range return a missing row. A plausible offset alone cannot establish record identity. A truncated full value raises `InvalidOperationException` when loaded, which can occur on first access to a lazy value.

`Row<TKey,TValue>.LinkToValue` is a read-only physical address for `SelectDirect` on the same table. Treat the returned bytes as read-only. For low-level `LTrieRow` access in the [audited .NET 8 build](okf/net8-audit/findings/N145-row-link.md), assigning a link resets loaded value data and cached value offsets. Use a fresh `SelectDirect` result when you need the key and value from a different record.

### 5.2 Partial values

In DBreeze.Net8 builds with the write validation fixes, `Insert`, `InsertPart` and `ChangeKey` reject null keys with `DBreezeException` (`KEY_CANT_BE_NULL`), including writable nested tables. This replaces `ArgumentNullException` for `Insert` and `NullReferenceException` for `InsertPart`. A regular insert can still store a null value. `ChangeKey` checks both keys before lookup, even for a missing source. Empty keys remain valid. In 1.138 and 1.143 a null destination can silently delete the source. When catching a rejected null partial value or oversized key, the fixed build keeps earlier edits pending. Use `Rollback()` to discard them. Do not rely on this for other failures.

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

In the [audited .NET 8 build](okf/net8-audit/findings/N077-partial-range.md), a same-length InsertPart on an overwritable non-null value snapshots only the patch in built-in storage. You can reuse the patch array after the call. Growth and forced relocation can still allocate a full record. NestedTable.InsertPart reports WasUpdated for an existing key. Older releases returned false even for updates. Nested collection replacement uses default key equality even if the supplied collection has a custom comparer.

With the [.NET 8 overwrite fix](okf/net8-audit/findings/N076-partial-overwrite.md), `InsertPart` writes changes to an existing key at a new address when overwrite is disabled, including when there was sufficient reserved space. After commit, the previous address still reads the previous value.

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

The audited .NET 8 [StorageLayer](okf/net8-audit/findings/N084-storage-name.md) accepts nonnumeric file names on DISK and RemoteInstance when Backup is inactive at open. Use a numeric file name for backup or direct access from older versions. The path identifies the data file and its .rol and .rhp companions.

For direct StorageLayer calls, use Length as the confirmed boundary of the open storage. A raw rollback preserves append addresses. The tail may still be readable by the writer or after reopening a disk file. Ordinary transaction reads follow the published trie root. [Storage phase and raw reads](okf/net8-audit/findings/N164-storage-phase.md).

In the audited .NET 8 build, you can reuse a byte array passed to either data-block write after the call returns successfully. You can also reuse arrays passed to the built-in StorageLayer after a successful write call. Commit still controls publication. [Buffer ownership](okf/net8-audit/findings/N146-write-buffer.md).

Pass `null` to allocate a new block. On update, use the descriptor returned by the same table. The [audited .NET 8 build](okf/net8-audit/findings/N066-block-address.md) checks the descriptor structure before accessing the block. The descriptor identifies a location in the original storage.

- `Transaction.InsertDataBlock` and `NestedTable.InsertDataBlock` return a 16-byte descriptor on success. If a row stores it, write the returned descriptor to that row in the same transaction before `Commit`, even when the payload retains its offset.
- `InsertDataBlockWithFixedAddress<T>` returns a 16-byte identifier. Persist it when the block is created. Updates return the existing identifier and write the new payload descriptor behind it.
- `SelectDataBlock` and `SelectDataBlockWithFixedAddress<T>` read directly from transaction plus pointer.

In the [audited .NET 8 build](okf/net8-audit/findings/N117-dynamic-empty-block.md), an empty `byte[]` sets the logical length to zero. Reusing an existing reservation preserves its offset and capacity. A `null` payload reads back as `null`.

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

#### DataAsTree in DBreeze.Net8

Construct `DBreeze.DataStructures.DataAsTree` with the table name and current transaction. Synchronize the table before writing. `AddNodes` consumes the source once. Arrays and ordinary lists share a counter write. An iterator can run application code between items. If an input or iterator error is caught, `Commit` keeps completed nodes. Use `Rollback` for all-or-nothing processing and obtain fresh objects for the retry. Explicit positive node IDs can advance the automatic counter.

`GetChildren()` and `GetFirstLevelChildrenNodesByParentId(id)` read immediate children. Set `NodeContent` explicitly when renaming to retain data. A null value clears it. Use a consistent culture for writes. Pass the stored lowercase prefix to `GetNodesByName`. A rename or removal across cultures may scan the name index. Limit names to 255 UTF-8 bytes for older readers. The current reader also recognizes the historical 256-byte representation.

### 5.5 Ordered bulk insert, update, and delete

The order of **keys**, not values, is important for high-volume mutations. DBreeze orders serialized key bytes. A monotonically ascending key stream lets LTrie reuse its current generation-map path for longer and reduces branch switching, node I/O, and generation-map churn. On a large disk table this can be drastically faster than applying the same keys in random order; the benefit depends on the storage, key distribution, payload, and batch size and must be measured for the application.

Prefer the lowest-overhead strategy that produces ascending serialized keys:

| Input/workload | Preferred strategy | Important trade-off |
|:---------------|:-------------------|:--------------------|
| Ascending insert | Direct `Insert` in one transaction | Fast path; no RKS buffering or sorting cost. |
| Random insert | Pre-sort and call `Insert`, or use RKS | Pre-sort is leaner when the complete batch already fits application memory; RKS also coalesces duplicate keys. |
| Ascending update | Direct `Insert` for the existing keys | An update uses the same `Insert` API and benefits from the same ordering. |
| Random update | Pre-sort or use RKS | Consider `Technical_SetTable_OverwriteIsNotAllowed` only when measured speed justifies file growth. |
| Random delete | Sort ascending, then call `RemoveKey` | Usually avoids the branch churn of random direct deletes; RKS Remove is the buffered alternative. |
| Mixed insert/remove | RKS with explicit bounded `Flush` | RKS preserves one final operation per serialized key and flushes remaining removes before inserts. |

For insert-only writes to a legacy float or double table, include [LegacyNumericInsert.cs](../../DBreeze.Net8.Tests/LegacyNumericInsert.cs) in your .NET 8 application and import DBreeze.Deployment. Check the [result](okf/net8-audit/findings/N100-numeric-keys.md#-5103-вставка-без-округления-и-замены-ключа) of tx.InsertNumericIfAbsent("prices", price, value). Inserted needs Commit. Exists keeps the occupied byte key intact. InexactKey rejects a lossy input or a double endpoint unreadable by older versions. Do not retry with ordinary Insert. Existing point reads and updates still use rounded keys.

With the matching updated DLL and LegacyNumericInsert.cs, [InsertNumericIfAbsent](okf/net8-audit/findings/N100-numeric-keys.md#-5106-очередь-перед-условной-вставкой-числа) flushes earlier RandomKeySorter operations for this table before checking the number. The writer sees this batch even on Exists. Other tables stay buffered. InexactKey leaves the batch pending. Rollback undoes the applied batch together with the conditional insert. Subsequent queued writes can still supersede it. Keep the original sorter field when using older assemblies.

For a homogeneous decimal table, use [InsertNumericIfAbsent](okf/net8-audit/findings/N100-numeric-keys.md#-5104-вставка-численно-равных-decimal) from the same source with the matching .NET 8 DLL. The writer compares numeric values, including all scales and both signs of zero. If 1.00m exists, inserting 1m returns Exists and leaves the original bytes intact. Commit an Inserted result. Use an inclusive numeric range with equal endpoints to find all stored scales. Ordinary Insert and Select still compare encoded keys. Existing duplicates remain. The [writer prefix check](okf/net8-audit/findings/N100-numeric-keys.md#-5104-одно-чтение-ключа-decimal) reads a compressed leaf once even when the requested scale differs. A shared branch may still need a bounded scan. A decimal call against an earlier DLL throws MissingMethodException.

For an update or removal of a specific numeric row, call SynchronizeTables before selecting it. With [NumericRanges.cs](../../DBreeze.Net8.Tests/NumericRanges.cs) and the matching .NET 8 assembly, use [row.CopyStoredNumericKey()](okf/net8-audit/findings/N100-numeric-keys.md#-5105-исходный-ключ-выбранной-строки) on an existing decimal, float or double row. Finish enumeration and pass that byte array to Insert or RemoveKey in the same table and transaction. Re-encoding a historical decimal may target a different row. This does not recover an overwritten value.

For numeric intervals on an existing homogeneous table of built-in float, double or decimal keys, include [NumericRanges.cs](../../DBreeze.Net8.Tests/NumericRanges.cs) with the matching audited .NET 8 DLL and import DBreeze.Deployment. Call tx.SelectNumericForwardFromTo<double, int>("prices", 0d, true, 1d, true) or SelectNumericBackwardFromTo with descending bounds. These methods compare stored numbers after decoding. For [float or double equality](okf/net8-audit/findings/N100-numeric-keys.md#-5102-точечный-поиск-float-и-double), pass the same bound twice with both flags true. The audited DLL uses one lookup and checks the decoded number. A normal Select can also match a rounded neighbour. Neither lookup recovers the original input after a collision. [Decimal scans](okf/net8-audit/findings/N100-numeric-keys.md#-5102-последняя-ветвь-диапазона-decimal) preserve stored byte order on ties and reverse it for backward scans. For [one decimal value](okf/net8-audit/findings/N100-numeric-keys.md#-5102-поиск-одного-ненулевого-decimal), use equal inclusive bounds. Enumerate all matches since 1m and 1.00m can coexist. [Decimal ranges including zero](okf/net8-audit/findings/N100-numeric-keys.md#-5102-диапазон-decimal-с-границей-у-нуля) preserve all stored signs and scales. Use an [inclusive zero-to-zero interval](okf/net8-audit/findings/N100-numeric-keys.md#-5102-точный-поиск-нуля-в-диапазоне-decimal) to read every stored zero in byte order. The normal range API uses byte order. Older DLLs throw MissingMethodException on the new calls. See [numeric ranges](okf/net8-audit/findings/N100-numeric-keys.md#-5102-числовые-диапазоны-в-существующих-таблицах).

When moving a closed database between Windows and Linux, a large decimal key near a power of ten can re-encode differently. A point lookup can miss an existing row. Verify [stored key bytes](okf/net8-audit/platforms.md) before updating the index.

Use integral keys for fixed-point units after checking the range. Legacy decimal range order can differ from numeric order. Adjacent float or double inputs can map to the same key. For a separate, exact index in a .NET 8 application include [ExactNumericKeys.cs](../../DBreeze.Net8.Tests/ExactNumericKeys.cs) and [ExactNumericIndexes.cs](../../DBreeze.Net8.Tests/ExactNumericIndexes.cs) in that application. Follow the [build and verification procedure](okf/net8-audit/findings/N100-numeric-keys.md#-510-точные-индексы-и-проверка-переноса). Use an independent sorted snapshot and a fresh table. Verify again after reopening before switching readers and writers. Keep existing tables on their original encoding. Rebuild the application with the [updated verification helper](okf/net8-audit/findings/N100-numeric-keys.md#-5101-длина-ключа-при-проверке-числового-индекса) before switching indexes. It checks full key widths and throws InvalidDataException for a length mismatch.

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

`RandomKeySorter` is the safer convenience for random or mixed batches. Keep the original field value. Assigning a different sorter does not redirect transaction methods in the audited .NET 8 build. Direct calls on an assigned sorter still act on its original transaction. It serializes keys, keeps only the last buffered operation for each serialized key, sorts by exact byte-lexicographic DBreeze order, then applies the remaining removals followed by inserts. `Commit()` flushes it automatically; explicit flushes bound retained memory:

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

    tran.RandomKeySorter.Flush("events");
    tran.Commit();
}
```

The equivalent field API is `tran.RandomKeySorter.Insert(...)`, `.Remove(...)`, `.Flush(table)`, and `.Flush()`. Do not rely on `AutomaticFlushLimitQuantityPerTable`; it is retained for compatibility but is not an active automatic limit. Smaller explicit chunks retain less memory, but each chunk is sorted independently and therefore shortens the globally ordered run. RKS retains serialized keys and values until flush; do not mutate a supplied mutable `byte[]` value before that flush or commit.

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

With the .NET 8 overwrite fix, `Technical_SetTable_OverwriteIsNotAllowed` applies to the specified table across `Commit()` and `Rollback()` until `Transaction.Dispose()`. Set it before the updates you want to relocate. It can make random updates much more sequential, but may substantially increase the table file; treat that as an explicit speed/space trade-off. Benchmark it with representative data. It is not a default recommendation for every insert or delete workload.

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

In the [audited .NET 8 build](okf/net8-audit/findings/N082-empty-key.md), `StartFrom` and `SkipFrom` accept a zero-length byte array as the smallest key. `StartFrom` obeys the inclusion flag. `SkipFrom` excludes the start before skipping rows. An empty prefix still yields no rows. Use the unbounded traversal overload when you need the whole table.

### 5.7 Replacing a table file

For DBreeze.Net8 with [audit fix 4.15](okf/net8-audit/findings/N002-recovery.md), keep the schema, journal, table files and placement settings together. An unknown participant stops startup before any participant is finalized. Preserve the original files and verify a matching set on a copy. Finish outstanding additional remote journal groups before upgrading. An unregistered callback runs in the current process only. A group without registered tables writes no recovery record and performs no server flush.

The audited .NET 8 [table transfer](okf/net8-audit/findings/N026-missing-donor.md#-4103-инкрементальная-копия-после-переноса-таблицы) writes the full committed image to an active incremental backup. Allow space and time for a full table copy. If archive finalization fails after replacement, verify the live table before any further maintenance. Do not retry the transfer. Start a new backup chain with a verified full copy of the closed database, including alternative folders. Do the same for transfers omitted from older archives.

Use `RestoreTableFromTheOtherFile` only during exclusive local disk maintenance. A successful replacement consumes the source files. Keep a backup. Transaction rollback does not undo the replacement.

- For an external source, pass a dedicated offline file with `sourceTableBelongsToEngine: false`. The .NET 8 engine [rejects a recognized path to its own table](okf/net8-audit/findings/N026-missing-donor.md#-491-путь-собственной-таблицы-при-восстановлении) before acquiring the destination. For a local donor, synchronize both names and call `tx.RestoreTableFromTheOtherFile("orders", "donor", true)`. Do not pass an alias or link to a live database file. On Windows, [another path to the same registered directory](okf/net8-audit/findings/N026-missing-donor.md#-492-независимость-файлов-после-восстановления) also counts as local for that table number. A source with multiple hard links requires space for a full independent image. A hard link alone is not a backup.
- `sourceTableBelongsToEngine: true`: the argument is a source table name in the same engine; use a temporary table.

Reserve all participating names with `SynchronizeTables` and stop other access, including readers. In the current .NET 8 source, pending writes on the destination or internal source raise `InvalidOperationException`. Finish them with `Commit` or `Rollback` before retrying. Memory and remote storage are unsupported. An unregistered internal source or a missing or zero-byte source file (internal or external) raises `FileNotFoundException`. The external file is checked before acquiring the destination writer. Keep staged files outside the numbered table directories. The two sets of files, including .rol and .rhp, must be disjoint even for a new destination. A collision raises `ArgumentException`. Windows also checks file identity, including hard links. See [replacement paths](okf/net8-audit/findings/N026-missing-donor.md). A valid empty table is accepted. A structurally invalid nonempty source raises `InvalidDataException`. Allow time to traverse the reachable tree and account for active rollback records. Verify application values and nested data separately. After success, reacquire rows, pointers and nested tables before continuing. The current .NET 8 source keeps the internal donor name reserved and registered but detaches its consumed storage from subsequent commits. A restore can create the destination. Reading the consumed internal donor in this engine returns no rows without creating files. Opening it for writing or reading it after a restart can create a valid empty table under the original number. Restoring from it would then empty the destination. Verify the destination before retrying or reading the donor after a restart. See [donor lifetime](okf/net8-audit/findings/N026-missing-donor.md). Allow room for a full copy in the destination directory when crossing volumes or consuming an external donor with active rollback. An IOException during cleanup can report a completed replacement. After interruption keep all files, including any .restore-* remnants, and verify the destination on a copy before retrying or cleaning up. A Started log entry alone cannot determine the outcome. See [interrupted replacement](okf/net8-audit/findings/N027-restore-root.md). Verify backup completeness before starting recovery.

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
string path = engine.Scheme.GetTablePathFromTableName("users"); // or "MEMORY"
```

- `DeleteTable` deletes metadata plus data/rollback/helper files and is not transaction rollback.
- After an [internal restore](okf/net8-audit/findings/N026-missing-donor.md#-4102-повторное-использование-номера-донора-другой-базой), the live engine can reclaim the donor number only if its paths are free. Dropping or replacing the consumed name leaves later occupants intact. Keep each database in dedicated folders. Remove a temporary donor name after verifying the transfer and disposing the transaction, before closing the engine. A restart loses the in-memory ownership information.

- Before [RenameTable replaces a local DISK destination](okf/net8-audit/findings/N026-missing-donor.md#-4101-переименование-после-переноса-донора), the engine requires the source data file, .rol and .rhp. A newly initialized all-zero root cannot replace another table, even after an ordinary read recreates the files. A committed empty table is valid. A missing source file raises DBreezeException before the destination is replaced. OpenRegistered also requires these files for a new name. After an internal RestoreTableFromTheOtherFile, the donor name may still exist in the schema. Consult the maintenance log before accessing it after restart. An ordinary open may recreate empty files.

- In the [audited .NET 8 build](okf/net8-audit/findings/N087-active-table.md), `DeleteTable` and `RenameTable` reject an in-use destination with `DBreezeException` wrapping `InvalidOperationException`. A busy source delays rename outside a transaction. A thread with an active transaction on this engine gets an error for a busy source. Dispose transactions before maintenance. Never wait for a rename task while holding the source. Check whether replacing the destination is still appropriate before retrying. Renaming across storage locations is rejected.
- `GetUserTableNamesStartingWith(String.Empty)` lists all user tables.
- For a schema-local number, including masked MEMORY, compile [TableNumbers.cs](../../DBreeze.Net8.Tests/TableNumbers.cs) into your application with the [matching audited .NET 8 build](okf/net8-audit/findings/N023-placement.md#-433-номер-таблицы-из-схемы) and import `DBreeze.Deployment`. `engine.Scheme.TryGetTableNumber(name, out ulong number)` returns false and zero only for an absent valid name. Invalid arguments and read errors throw. Registration alone does not establish file ownership or row availability. This optional extension needs the paired internal method. Calling it with 1.138 or the original 1.143 throws `MissingMethodException`.
- Do not call `engine.Scheme.Dispose()` yourself. `DBreezeEngine` owns and disposes its Scheme. The method is public because `Scheme` implements `IDisposable`.

## 7. Ordered Bytes and Composite Keys

### 7.1 Conversion rule

DBreeze compares serialized keys lexicographically. Use DBreeze big-endian converters for integer components. Platform-endian `BitConverter` output is unsuitable for ordered keys.

[Numeric keys](okf/net8-audit/findings/N100-numeric-keys.md) have historical limits. Distinct floats or doubles can encode to the same key. Ranges across zero or different decimal scales can miss entries. For exact fixed-point keys, use checked integer units with an explicit scale and validate the reverse conversion. Keep a new encoding in a separate table. Audited .NET 8 decodes the two rounded double endpoints as finite minimum and maximum values usable for lookup. Earlier readers can return infinity. The file format and rounding precision are unchanged.

| Type | Key bytes | To bytes | From bytes |
|:-----|----------:|:---------|:-----------|
| `byte`, `sbyte`, `bool` | 1 | `To_1_byte_array()` | `To_Byte()`, `To_SByte()`, `To_Bool()` |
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

Most nullable numeric forms prepend a one-byte null marker and use the correspondingly named 3/5/9/10/16-byte functions. `bool?` occupies one byte with three states. Null keys are invalid for writes. In the [audited .NET 8 build](okf/net8-audit/findings/N097-nullable-enum.md), a non-null `E?` enum key has the same bytes and ordering as `E`. Without custom serializers, a present `E?` value also uses the exact width of `E`, including unnamed codes. A null value stays distinct from zero. Keep the same pair of process-wide byte serializers for existing custom `E?` values. Key decoding bypasses them. With 1.138 and 1.143, use `E` for native data and check raw bytes separately for null values.

### 7.2 `.ToIndex()` versus `.ToBytes()`

- `5.ToIndex(100L)` encodes the leading integer as one index byte, followed by the 8-byte `long`: 9 bytes total.
- `5.ToBytes(100L)` encodes `int` at its normal 4 bytes, followed by the 8-byte `long`: 12 bytes total.

In [audited DBreeze.Net8](okf/net8-audit/findings/N098-temporary-buffers.md), common built-in components are encoded directly into the result. The returned array is independent of byte-array inputs. Custom serializers run once per component in input order. The params array and boxing at the call site can still allocate.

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

In the [audited .NET 8 build](okf/net8-audit/findings/N106-numeric-limits.md), `Concat`, `ConcatMany` and `DoubleArrayToByteArray` throw `ArgumentOutOfRangeException` if the result would exceed `Array.MaxLength`. Split larger arrays before encoding. Do not mutate the source collections while concatenating. Raw doubles keep all bits in native order. For sortable keys and values, non-finite `float` throws `ArgumentOutOfRangeException` and non-finite `double` throws `ArgumentException`.

In the [audited .NET 8 build](okf/net8-audit/findings/N105-byte-order.md), both spellings of IndexOfStringInByteArray return -1 for a pattern that encodes to zero bytes. Use the sign of ByteListComparer.Compare. BytesAction_GoOneBitDown_NoArrayGrow_BigEndian subtracts one from a fixed-width unsigned big-endian value and preserves its width. Zero, null and empty input have no predecessor and return null. For an exclusive upper key bound, pass includeStopKey = false to SelectForwardFromTo, especially for variable-length keys.

[.NET 8 utility behavior](okf/net8-audit/findings/N161-utilities.md). MixedMurMurHash3_128_Stream reads from the current position and leaves the stream open. For a 1% error rate use `new BloomFilter.Filter<int>(100, 0.01f, null)`. Explicit k must be positive. FastRandom.Reinitialise clears buffered bits. Wide Next intervals and previously rounded-up NextFloat values have corrected results.

Useful byte helpers include `ConcatMany`, `Substring`, `CopyInsideArrayCanGrow`, `ToBytesString`, `ToByteArrayFromHex`, and fixed-size string columns via `To_FixedSizeColumn` / `From_FixedSizeColumn`.

### 7.3 Serialized value wrappers

DBreeze also exposes value wrappers:

```csharp
tran.Insert<uint, DbMJSON<Article>>("articles-json", 1U, new Article());
tran.Insert<uint, DbXML<Article>>("articles-xml", 1U, new Article());

Row<uint, DbMJSON<Article>> row =
    tran.Select<uint, DbMJSON<Article>>("articles-json", 1U);
if (row.Exists)
{
    Article value = row.Value.Get;
    string serialized = row.Value.SerializedObject;
}
```

For .NET 8 trimming and Native AOT, retain constructors, fields, accessors and conditional serialization methods of every reflected model, including nested types. Concrete calendar models use the [portable XML path](okf/net8-audit/platforms.md) when runtime code generation is unavailable. Test the published app with old data. For polymorphic or custom XML mappings, use explicit ISO string members.

On .NET 8, [DbXML](okf/net8-audit/findings/N039-dbxml.md) preserves whitespace-only strings. New XML encodes CR as a character reference. DateOnly and TimeOnly work as root values, arrays or List elements, including nullable items. [Concrete application classes](okf/net8-audit/findings/N112-dbxml-members.md) can also declare DateOnly and TimeOnly fields and properties, including nested objects and lists. Upgrade all readers and writers before saving typed dates. Previous DLLs read dates and times as minimum values. Old empty elements have no recoverable date or time. For polymorphic contracts with XmlInclude or mixed-version deployments, keep explicit ISO string properties with XmlIgnore on the typed members.

[GZip and Brotli](okf/net8-audit/findings/N045-stream-end.md) on .NET 8. Incomplete nonempty streams raise InvalidDataException. Empty input still yields null for GZip and an empty array for Brotli. Discard any partial data in a caller-supplied output stream on failure.

[Brotli files](okf/net8-audit/findings/N044-brotli-file.md) on .NET 8. A bad level, decoding failure or reported cancellation leaves the destination unchanged. Allow temporary space in the output directory above 1,152 KiB when decompressing or compressing with a cancellable token. Cancellation ends before the final in-place write. An I/O error during that write can leave partial data.

[Biser binary collections](okf/net8-audit/findings/N091-biser-cursor.md) on .NET 8. Consume one whole element per callback or iteration. Use foreach or dispose the iterator to advance past the frame after a break. On callback failure, earlier elements remain in the destination. An absent trailing field still returns its default. Truncated fields and UInt64 overflow raise FormatException. ToTarget reports overflow with ArgumentOutOfRangeException. Old binaries can misread byte lists starting at 128 bytes of payload.

[Biser unsigned fields](okf/net8-audit/findings/N152-biser-unsigned.md) on .NET 8. Read Add(ushort) with GetUShort and Add(ushort?) with GetUShort_NULL. Remove manual compensation for the old ZigZag decoding after upgrading. PROTO supports all UInt32 keys and set members. Older readers misread nonzero UInt16 fields and reject UInt32 keys or set members above 268435455. A zero-length byte array decodes as null in the UInt32 map and as an empty array in lists. On malformed PROTO data, discard the destination dictionary if partial results are unsuitable. Earlier completed entries remain present.

[Biser JSON](okf/net8-audit/findings/N089-biser-json.md) on .NET 8. Consume or skip one value per GetList or GetDictionary step. Empty containers yield no items. Add enumerates a sequence once. GetJSON returns a snapshot, explicit styles apply to that call. Readers accept legacy literal controls and standard escapes. For interoperable control characters, set the AppContext switch DBreeze.Biser.Json.EscapeControlCharacters at startup before first use, only if all readers support escapes. Older DBreeze readers misread them. The default retains raw controls for compatibility.

[Biser JavaScript integers](okf/net8-audit/findings/N134-js-ulong.md) on .NET 8. JSAdd(ulong) accepts 0 through 999,999,999,999,999. Larger values throw before writing a field. Legacy streams may contain a negative value from unsigned conversion. For full-width unsigned fields use binary Add(ulong) and GetULong() when both ends agree on that protocol.

[Biser dates](okf/net8-audit/findings/N040-biser-dates.md) on .NET 8. Encoder.Add(DateTime) stores ticks without Kind. JSAdd stores rounded UTC milliseconds and caps the upper endpoint at 9999-12-31T23:59:59.999Z. JSON Default and EpochTime store the Unix epoch delta in ticks as UInt64 with whole-millisecond precision. For dates before 1970 with older readers or for JavaScript, prefer DateTimeStyle.Javascript or ISO with explicit UTC. An ISO offset at a calendar boundary can produce UTC when Local cannot represent the instant, or FormatException when neither fits.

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

In the current .NET 8 build an empty string is one valid set member. Passing an empty HashSet with replacement enabled clears the selected set. With replacement disabled, passing an empty set leaves existing keys in place. Older readers can report a null key at the end of a record. If an earlier clear left a row behind, verify the expected contents before repeating the clear. See [collection replacement](okf/net8-audit/findings/N082-empty-key.md).

```csharp
var roles = new Dictionary<int, string> { { 1, "admin" }, { 2, "reader" } };
var flags = new HashSet<int> { 10, 20 };

using (var tran = engine.GetTransaction())
{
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

In DBreeze.Net8, built-in conversions work before the first engine opens. Assigning `DataTypesConvertor.TYPE_*` fields no longer redirects built-in conversions or identity counters. Configure `CustomSerializator.ByteArraySerializator` and `ByteArrayDeSerializator` as a pair before first use. All engines sharing the loaded type share these delegates. A change to the serialized layout requires an application migration.

Use a consistent `TIdentity` at each `ObjectGetNewIdentity` address. The supported types are `short`, `ushort`, `int`, `uint`, `long` and `ulong`. A width mismatch with stored or pending bytes raises `InvalidOperationException` before replacing the counter. Signed and unsigned types of equal width cannot be distinguished from the stored bytes. Unsupported types fail before table creation.

`DBreezeObject<T>` stores one entity plus up to 255 index definitions in the same table. Exactly one index should be primary; secondary index keys automatically include the primary key for uniqueness.

```csharp
public sealed class User
{
    public long Id;
    public string Name;
    public DateTime CreatedUtc;
}

byte[] objectAddress;
using (var tran = engine.GetTransaction())
{
    long id = tran.ObjectGetNewIdentity<long>("users");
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

    Row<byte[], byte[]> row = tran.Select<byte[], byte[]>("users", 1.ToIndex(1L));
    if (row.Exists)
    {
        DBreeze.Objects.DBreezeObject<User> indexed = row.ObjectGet<User>();
    }
}
```

On [.NET 8](okf/net8-audit/findings/N063-object-index.md), use index numbers 1–255 and a non-null primary key. Use NewEntity only for known new entries. If an update moves the object to a different address, fetch a fresh wrapper before updating it again. When a primary key changes, supply all affected secondary indexes. A secondary key without a primary suffix must be unique within your application.

For update, read the wrapper, update `Entity`, rebuild its complete desired `Indexes`, then call `ObjectInsert` with `NewEntity = false`. An index with `null` value removes that secondary index. `ObjectRemove(table, primaryIndexBytes)` removes the entity and its indexes. `speedUpdate` is for deliberate large batch workflows and can grow the file.

### 8.3 Nested tables

Nested/fractal tables store table roots inside parent row values. Each root consumes a 64-byte slot (`tableIndex 0` uses bytes 0..63, index 1 uses 64..127, etc.). Prefer composite keys for new flat schemas; use nested tables when hierarchical isolation is valuable.

Nested storage in the [audited .NET 8 build](okf/net8-audit/findings/N034-nested-width.md) uses five-byte on-disk links even with a custom master `TrieSettings.POINTER_LENGTH`. Keep the original master width when reopening a raw `LTrie` file. A legacy nested root with the known mixed-width layout raises `InvalidDataException`.

In the [audited .NET 8 build](okf/net8-audit/findings/N078-nested-slot-index.md), valid `tableIndex` values for 64-byte slots run from 0 to 33,554,430 inclusive, subject to value size and available storage. An out-of-range write throws `ArgumentOutOfRangeException` for `tableIndex`. An out-of-range read returns a missing nested table.

In the [audited .NET 8 build](okf/net8-audit/findings/N060-nested-write-key.md), nested writes validate the encoded parent key before reserving a writer. `null` raises `KEY_CANT_BE_NULL`, including a string wrapper that encodes to `null`. A key longer than 65,535 encoded bytes raises `KEY_IS_TOO_LONG`. Earlier edits remain pending. A parent value of `null` and a zero-length encoded key remain valid.

- `InsertTable` obtains a writable nested table and creates it if required.
- `SelectTable` obtains a read-only handle without creating physical data.
- The parent transaction commits nested writes. After deleting a parent or rolling back its first creation, reacquire the child with `InsertTable`. DBreeze.Net8 1.143 can silently lose writes through the old handle. The .NET 8 fix for [4.58.1](okf/net8-audit/findings/N130-stale-handle.md) rejects them with `InvalidOperationException`. Rolling back a deletion restores the original open slots. After a committed deletion, reopen read handles as well.
- Close every handle you obtain. With the [DBreeze.Net8 lifetime fix](okf/net8-audit/findings/N119-nested-lifetime.md), a live descendant retains its ancestor trees even if you close an intermediate handle after `Commit`. Older DLLs can require you to keep the chain open. A descendant cannot extend the transaction or preserve a deleted parent row.
- Dictionary and hash set helpers close their private handles in the fixed .NET 8 build. Set the nested overwrite policy using a writable handle. Keep a handle open across calls in the same transaction to retain the tree and its setting. The policy is independent of the parent and sibling slots and expires when the transaction is disposed. For repeated reads of the same slot, open it once and use its parameterless `SelectDictionary<TKey, TValue>()` overload.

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

In the [audited .NET 8 build](okf/net8-audit/findings/N021-multikey-copy.md), `CloneMultiKeyDictionary()` and `CloneMultiKeySortedDictionary()` return copies ready for enumeration and serialization. Set the application's `MultiKeyDictionary.ByteArraySerializator` before serializing. An `Add` rejected for a null key component leaves no empty prefix in plain, sorted or concurrent sorted typed dictionaries. A failed operation therefore no longer changes the order of later inserts. Existing codecs remain in control of the wire format.

#### MultiKey loads and prefixes

In the [audited .NET 8 build](okf/net8-audit/findings/N132-multikey-load.md), `Deserialize` replaces the dictionary only after the complete sequence has been consumed and disposed. A missing decoder leaves the dictionary untouched. A null result raises `InvalidDataException`. An empty sequence clears the dictionary. Retry from the beginning with a fresh input. Schedule concurrent writers separately if the replacement must not overwrite edits made during decoding. Concurrent serialization passes a snapshot of key/value pairs to the callback outside the lock. Reference values are shared.

Use a ValueTuple with 2–16 components. A longer prefix than the key has no matches. Removing it raises `ArgumentException`, including on an empty dictionary. Passing a null array to `Remove` raises `ArgumentNullException`. Use `Clear` for the whole dictionary.

### 8.4 Deep cloning with `CloneByExpressionTree()`

On .NET 8, preserve the reflected fields of application types when trimming. AOT uses the same reference map and rebuilds dictionaries and sets with the source comparer. Test [deep copying in the published application](okf/net8-audit/platforms.md), including aliases and lookups by copied keys.

Use `DBreeze.Utils.DeepCopyByExpressionTrees.CloneByExpressionTree<T>()` as an extension method to detach nested application data objects:

```csharp
using System.Collections.Generic;
using DBreeze.Utils;

var original = new List<List<int>> { new List<int> { 1, 2 } };
var clone = original.CloneByExpressionTree();
clone[0].Add(3); // original[0].Count remains 2
```

Prefer this helper over a recursive reflection copier for repeated cloning of application DTOs: it caches compiled expression-tree copy delegates by runtime type, reducing repeated reflection work. The first encounter builds/compiles the delegate; benchmark cold and warm calls for your actual types. Reflection is still used for type discovery and readonly reference-field writes.

- Recursively copies instance fields (including private/inherited fields), arrays, and structs containing references; copies basic values and reuses immutable strings. Constructors and property accessors are not invoked. `null` returns `null`.
- Normally omit `copiedReferencesDict`. For related roots pass one dictionary with reference equality. The .NET 8 implementation of [both copy methods](okf/clone-by-expression-tree.md) preserves shared bare objects and nonzero array bounds. A failed call removes its own new mappings. Assign `map[source] = replacement` to replace an existing mapping. Older shared-source targets can produce distinct clones of the same bare object.
- On .NET 8, exact `Dictionary<TKey,TValue>` and `HashSet<T>` types keep the original comparer instance and reinsert entries when elements need deep copying. Use a stable comparer. Duplicate keys after substitution throw. Custom collections require separate checks.
- Delegates/event handlers become `null`. Clone application data, not engines, transactions, streams, or other live resource owners. Verify trimming/AOT compatibility before use; the helper compiles expressions and accesses non-public fields.
- Available in the current Net8 build and shared-source builds enabled by `NET6FUNC`, `NET472`, `NETSTANDARD2_1`, or `NETCOREAPP2_0`; do not assume older Framework/Portable builds expose it. Shared implementation: `DBreeze/Utils/DeepCloneExpressionTree.cs`; Net8 implementation: `DBreeze.Net8/Utils/DeepCopyByExpressionTrees.cs`.

## 9. Text Search

DBreeze text search uses a word-aligned bitmap index and external `byte[]` document IDs.

- `containsWords`: substring-oriented indexing with configurable minimum length (default 3).
- `fullMatchWords`: exact tokens, ideal for tags.
- `TextInsert`: smart replacement of a document's searchable set.
- `TextAppend`: adds words without replacing the existing set.
- `TextRemove`: removes specified full-match words.
- `TextRemoveAll`: removes all searchable words for that document.
- `deferredIndexing: false`: index becomes available with commit; `true`: work continues in the engine background indexer.

On [.NET 8](okf/net8-audit/findings/N048-wabi-cycles.md), successive edits of a document build on its pending words. The last edit selects immediate or deferred indexing for that document. A repeated Commit keeps the indexed words. Rollback discards text work since the previous Commit. Use synchronous indexing when the index must be available at commit. In [audited .NET 8](okf/net8-audit/findings/N129-wabi-queue.md), the queue and document share a commit decision. Batch deferred edits in one transaction to spread the cost of journal flushes. After a crash, recover with this build before downgrading. Older readers ignore the queue flag in an interrupted commit. Check TextDefferedIndexingHasFailed in BackgroundTasksExternalNotifier if pending words remain invisible.

On [audited .NET 8](okf/net8-audit/findings/N102-wabi-suffix.md), TextInsert, TextAppend and TextRemove compare terms as stored in UTF-8. An unpaired UTF-16 surrogate and U+FFFD represent the same term. Word limits and suffix offsets still count UTF-16 code units. A split pair contributes U+FFFD at the cut. Use TextRemove with a full term or replace the document to rebuild its suffixes.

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

In [audited .NET 8](okf/net8-audit/findings/N016-wabi-frame.md), an incomplete word reference, missing bitmap slot or unsupported WABI header raises InvalidDataException. If indexing or migration stopped during preparation, call Rollback or dispose the transaction. Retrying Commit on a partially applied index raises InvalidOperationException. Restore a consistent copy or rebuild the index from the original documents before resuming updates.

In [audited .NET 8](okf/net8-audit/findings/N052-wabi-range.md), ignoreOnEmptyParameters skips input without terms, including an empty composite. An unmatched term still counts. ExternalDocumentIdStart and ExternalDocumentIdStop are inclusive byte keys evaluated at enumeration. Descending returns newest additions first and takes the high key as start. Reversing the direction reverses the order of addition. NoisyQuantity caps dictionary words per prefix. If SearchCriteriaIsNoisy is set, create a fresh TextSearchTable with a larger limit for full results. A capped subset can change after index migration.

Deferred indexing means commit completion is not a search-visibility barrier. Use `BackgroundTasksExternalNotifier` or an application-level readiness policy rather than arbitrary sleeps.

## 10. HNSW Vectors (NET472 / `NET6FUNC`)

Use one dedicated DBreeze table per vector index and never mix normal application rows into it. `float[]` is normally preferred over `double[]`. All vectors and queries in one table must have identical, non-zero dimensionality; validate this in application code.

In [audited .NET 8](okf/net8-audit/findings/N006-vector-cycles.md), VectorsInsert checks every point before the first replacement. For [HNSW vector data](okf/net8-audit/findings/N035-finite-vectors.md), NaN and infinity in any point or query raise ArgumentException. Queries validate on enumeration. Large finite inputs normalize without overflow. A non-finite distance from a stored point or external GetItem raises InvalidDataException. Inspect legacy coordinates with VectorsGetAll and rebuild from the original vectors if necessary. A null point raises ArgumentNullException. Zero or inconsistent dimension raises ArgumentException. Correct the list and retry. After an exception during graph mutation or storage flush, roll back the transaction. Reapply the same table parameters after Rollback, including the external loader and quantization settings. Finish enumerating queries before ending a transaction cycle. The full long range is available for external IDs.

[HNSW bucket counts on .NET 8](okf/net8-audit/findings/N003-vector-count.md). Count and soft delete share table metadata across float[] and double[]. Use the original coordinate type to access vectors. After a nonempty insert, switching coordinate types in the same transaction throws InvalidOperationException. Finish any active iterator before switching readers. Commit keeps the bindings. Rollback discards them. If older counts disagree with the live IDs, verify and rebuild the index from authoritative vectors.

[HNSW coordinates and queries on .NET 8](okf/net8-audit/findings/N113-vector-source.md). Use one precision, dimension and TurboQuant seed per table. Supply the original RandomSeed even when changing the write mode. Bind the options on the first table access in a new transaction. Replacing an ID removes its obsolete local encodings. A soft delete keeps coordinates for traversal. Existing files can contain conflicting encodings. Verify them against original vectors before rewriting. An external GetItem supplies coordinates on demand, including for traversal. Fetch by ID and enumeration can return a null vector. Distance evaluation requires two nonempty arrays of equal length. Search errors inside workers can surface as AggregateException. Retry with valid input in the same transaction.

[Audited .NET 8 HNSW](okf/net8-audit/findings/N010-vector-ids.md) validates all inputs and takes the last occurrence of each external ID within a VectorsInsert call, in order of last occurrence. Superseded inputs skip normalization. Older writers require distinct IDs. Rebuild previously duplicated indexes from authoritative vectors. Search can traverse deleted nodes. With ignoreDeleted=false a deleted ID remains eligible until replaced. Its old node is no longer a separate result after replacement. Avoid raw mutations of vector tables.

In [audited .NET 8](okf/net8-audit/findings/N160-turbo-cache.md), VectorsInsert and VectorsSearchSimilar normalize into graph-owned arrays. You can reuse the original float[] or double[] after the operation finishes. Older versions could change the array, including lossy reconstruction in MSE. Read the stored representation with VectorsGetByExternalId. The shared matrix cache reserves up to 64 MiB per precision and up to 32 dimension and seed pairs. Active graphs may keep additional matrices.

Vectors are normalized by the current API. Re-inserting an existing external ID adds the new vector and soft-deletes the old node. Deleted nodes remain for graph continuity/storage until an application compaction workflow rebuilds the table.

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
| `NeighbourSelection` | Pass the same choice on first access in every transaction. On [.NET 8](okf/net8-audit/findings/N174-hnsw-neighbors.md), it applies to the first bucket and additions to reopened buckets. Simple is the default. Heuristic favors diverse neighbors and may cost more during construction. Opening a table leaves existing edges intact. |
| `TurboQuant.Mode` | `None` disables quantization; `MSE` optimizes reconstruction; `InnerProduct` uses the residual/QJL path for inner-product estimation. |
| `TurboQuant.BitWidth` | On audited .NET 8, MSE accepts 1..8 and InnerProduct accepts 1..9. InnerProduct widths 1 and 2 both use one centroid bit plus one sign bit. Mode None disables quantization. |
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

In the audited .NET 8 build, graph workers see the calling transaction’s pending vector changes. Keep the public dirty-read setting unchanged. A stored external ID pointing to a missing or different node raises InvalidDataException during enumeration, removal or replacement. After a failed graph mutation, roll back before reusing the transaction. Rebuild inconsistent legacy indexes from authoritative vectors.

In the audited .NET 8 build, set a positive BucketSize before the first vector operation in a transaction. The first call binds it for that table and precision. A non-positive value permits reads and soft deletion, but a non-empty insert then requires a new transaction or a new binding after Rollback. BucketSize is a batch threshold. A batch can exceed it. Legacy graphs with gaps in bucket IDs can be read and extended without renumbering.

For local float[] payloads use the same TurboQuant settings used to write the table. Mode.None or a non-positive BitWidth disables quantization. MSE accepts 1–8 bits and InnerProduct accepts 1–9 bits. An unknown enabled mode or excessive width raises ArgumentOutOfRangeException before accessing coordinates. A null local TurboQuant object raises ArgumentNullException. A failed initial bind can be retried with valid settings. For an already bound active object, correct the original fields. Missing coordinates from older writes require the original vectors.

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
- In [.NET 8](okf/net8-audit/findings/N085-resource-cursor.md), prefix reads enumerate persisted names and honor in-memory overrides. After a write to storage the cursor resumes strictly beyond its last key in the original direction. Names held only in memory require a point or batch read.
- On .NET 8, a value conversion failure in point, batch or prefix reads raises `DBreezeException`. Inspect `InnerException` for the conversion error.
- `Remove(IList<string>)` prepares all keys before deleting and commits the batch together.

For standalone [DbReaderWriterLock](okf/net8-audit/findings/N144-lock-dispose.md) usage, coordinate shutdown with active and waiting callers. If `Dispose` throws `SynchronizationLockException`, complete the outstanding lock activity and retry. The .NET 8 wrapper serializes concurrent disposal attempts.

## 12. High-Load Checklist

- In [audited DBreeze.Net8](okf/net8-audit/findings/N148-speed-statistic.md), SpeedStatistic counts all starts on the same counter but measures one shared interval. ToConsole enables stdout in Release. PrintOut with reset clears the sample before calling the output writer.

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
