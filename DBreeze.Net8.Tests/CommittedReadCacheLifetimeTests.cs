using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using DBreeze;

internal static class CommittedReadCacheLifetimeTests
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private static Type Type(string name) => typeof(DBreezeEngine).Assembly.GetType("DBreeze.LianaTrie." + name)!;
    private static object Field(object value, string name) => value.GetType().GetField(name, Instance)!.GetValue(value)!;
    private static object Property(object value, string name) => value.GetType().GetProperty(name, Instance)!.GetValue(value)!;
    private static object Call(object value, string name, params object[] args) => value.GetType().GetMethod(name, Instance)!.Invoke(value, args)!;
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Collect() { GC.Collect(2, GCCollectionMode.Forced, true, true); GC.WaitForPendingFinalizers(); GC.Collect(2, GCCollectionMode.Forced, true, true); }
    private static int Count(object collection) => (int)Property(collection, "Count");
    private static string Folder(string test) => Path.Combine(Environment.GetEnvironmentVariable("DBREEZE_TEST_ROOT")
        ?? throw new Exception("DBREEZE_TEST_ROOT is required."), test + "-" + Guid.NewGuid().ToString("N"));
    private static object Manager(DBreezeConfiguration configuration)
    {
        object managers = Type("CommittedReadNodeCacheRegistry").GetField("Managers", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        object[] args = { configuration, null };
        Check((bool)managers.GetType().GetMethod("TryGetValue")!.Invoke(managers, args)!, "Cache manager is missing.");
        return args[1];
    }
    private static void Warm(DBreezeEngine engine, string[] keys)
    {
        for (int read = 0; read < 2; read++)
        {
            using var tx = engine.GetTransaction();
            foreach (string key in keys) Check(tx.Select<string, byte[]>("cache-lifetime", key).Exists, "Stored key was lost.");
        }
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Capture(object manager) => new(Property(CacheOrderProbe.Global(manager).First(), "Node"));

    internal static void IntrusiveRemovalPreservesBothOrders()
    {
        object manager = Activator.CreateInstance(Type("CommittedReadNodeCacheManager"), true)!;
        Check(CacheOrderProbe.IsIntrusive(manager), "Intrusive DLL required.");
        object firstTable = Call(manager, "CreateTableCache", (object)null);
        object secondTable = Call(manager, "CreateTableCache", (object)null);
        object sync = Field(manager, "_sync");
        // Interleave tables to exercise different neighbours in the two orders.
        for (ulong i = 0; i < 6; i++)
        {
            object node = Activator.CreateInstance(Type("CommittedReadNode"), Instance, null, new object[] { i, 0, new ulong[257] }, null)!;
            object key = Activator.CreateInstance(Type("CommittedReadNodeCacheKey"), Instance, null, new object[] { 0L, i }, null)!;
            Call(manager, "Admit", i % 2 == 0 ? firstTable : secondTable, key, node);
        }
        object[] original = CacheOrderProbe.Global(manager);
        var expected = original.ToList();
        // Middle, first, last, then a table's sole entry, and the manager's sole entry.
        foreach (int index in new[] { 2, 0, 5, 4, 1, 3 })
        {
            object entry = original[index], table = Property(entry, "Table");
            long bytes = (long)Field(manager, "_retainedBytes");
            lock (sync)
            {
                Check((bool)Call(table, "Remove", entry), "First removal failed.");
                Check(!(bool)Call(table, "Remove", entry), "Repeated removal changed the cache.");
            }
            expected.Remove(entry);
            Check((long)Field(manager, "_retainedBytes") == bytes - (int)Property(entry, "Weight"), "Removal accounting differs.");
            foreach (string link in new[] { "GlobalPrevious", "GlobalNext", "TablePrevious", "TableNext" })
                Check(Field(entry, link) == null, "Retired entry retains neighbours: " + link);
            Check(CacheOrderProbe.Global(manager).SequenceEqual(expected), "Global FIFO order changed.");
            foreach (object owner in new[] { firstTable, secondTable })
            {
                object[] order = CacheOrderProbe.Table(owner);
                Check(order.SequenceEqual(expected.Where(e => ReferenceEquals(Property(e, "Table"), owner))), "Table FIFO order changed.");
                Check(order.Length == Count(Field(owner, "_entries")), "Table FIFO and dictionary differ.");
                object key = Property(entry, "Key");
                int hash = (int)Property(key, "HotHash");
                var front = (Array)Field(owner, "_hotFront");
                Check(!ReferenceEquals(front.GetValue(hash & (front.Length - 1)), entry), "Removed entry remains in hot front.");
            }
        }
        Call(firstTable, "Dispose"); Call(secondTable, "Dispose");
        Check((long)Field(manager, "_retainedBytes") == 0, "Empty manager retains accounting.");
    }

    private static void CommittedPathsFollowChildAddresses()
    {
        foreach (bool disk in new[] { false, true })
        {
            string folder = Folder(nameof(CommittedPathsFollowChildAddresses));
            const string name = "paths";
            try
            {
                using var engine = new DBreezeEngine(new DBreezeConfiguration
                {
                    Storage = disk ? DBreezeConfiguration.eStorage.DISK : DBreezeConfiguration.eStorage.MEMORY,
                    DBreezeDataFolderName = folder
                });
                var keys = new List<byte[]> { new byte[] { 117 }, new byte[] { 119 } };
                foreach (byte branch in new byte[] { 117, 119 })
                foreach (int length in new[] { 2, 16, 17, 32, 33, 65 })
                foreach (byte tail in new byte[] { 0, 1, 255 })
                {
                    var key = Enumerable.Repeat(branch, length).ToArray();
                    key[^1] = tail;
                    keys.Add(key);
                }
                using (var writer = engine.GetTransaction())
                {
                    for (int i = 0; i < keys.Count; i++)
                        writer.Insert(name, keys[i], new byte[] { (byte)(i + 1) });
                    writer.Commit();
                }
                using var tx = engine.GetTransaction();
                Check(tx.Select<byte[], byte[]>(name, keys[0]).Value.Single() == 1, "Missing first terminal.");
                var entries = (IDictionary)Field(tx, "transactionReadTables");
                var root = (DBreeze.LianaTrie.LTrieRootNode)Property(entries[name]!, "ReadRoot");
                Array PathNodes() => (Array)Field(root, "_committedReadPathNodes");
                var firstPath = PathNodes();
                var links = (ulong[])Field(firstPath.GetValue(0)!, "_links");
                Check(links.Length == 3, "Sparse root must only cover labels 117 through 119.");
                foreach (byte label in new byte[] { 0, 116, 118, 120, 255 })
                {
                    byte[] absent = new byte[ushort.MaxValue];
                    absent[0] = label;
                    Check(!tx.Select<byte[], byte[]>(name, absent).Exists, "Unexpected child or gap.");
                }
                Check(ReferenceEquals(firstPath, PathNodes()) && firstPath.Length < 64,
                    "A long miss reserved a path by key length.");
                // Exercise concurrent growth and eviction of hints on the same read root.
                Parallel.For(0, 4, thread =>
                {
                    for (int i = 0; i < 256; i++)
                    {
                        int id = (i * 13 + thread * 19) % keys.Count;
                        var key = keys[id];
                        var row = root.Tree.GetKey(ref key, root, (i & 1) != 0);
                        Check(row.Exists && row.GetFullValue(true)!.Single() == id + 1,
                            "Branch switch used another node.");
                    }
                });
                foreach (bool lazy in new[] { true, false })
                {
                    tx.ValuesLazyLoadingIsOn = lazy;
                    for (int i = keys.Count - 1; i >= 0; i--)
                        Check(tx.Select<byte[], byte[]>(name, keys[i]).Value.Single() == i + 1, "Lost prefix or terminal.");
                }
                Check(PathNodes().Length >= 64, "Deep path never grew.");
            }
            finally
            {
                if (disk && Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }
    }

    internal static void PrimaryCacheAllocatesOnDemand()
    {
        CommittedPathsFollowChildAddresses();
        foreach (var (disk, memoryRule) in new[] { (false, false), (true, false), (false, true), (true, true) })
        {
            string folder = Folder(nameof(PrimaryCacheAllocatesOnDemand));
            var cfg = new DBreezeConfiguration
            {
                Storage = disk ? DBreezeConfiguration.eStorage.DISK : DBreezeConfiguration.eStorage.MEMORY,
                DBreezeDataFolderName = folder
            };
            if (memoryRule)
                cfg.AlternativeTablesLocations["single"] = string.Empty;
            object manager;
            try
            {
                using (var engine = new DBreezeEngine(cfg))
                {
                    manager = Manager(cfg);
                    const string name = "single";
                    using var owner = engine.GetTransaction();
                    owner.Insert(name, 1, 123);
                    owner.Commit();
                    var holder = (IDictionary)Field(engine.Scheme, "_openTablesHolder");
                    object tree = Field(holder["@ut" + name], "Trie");
                    object cache = Field(tree, "CommittedReadNodeCache");
                    Check(cache != null, "A local table has no committed cache.");
                    long reserved = (long)Property(cache, "RetainedBytes");
                    Check(reserved == 2048, "Unexpected front reservation.");

                    void CheckEmpty()
                    {
                        Check(Field(cache, "_admission") == null, "Allocated pages for one slot.");
                        Check(Field(cache, "_hotFront") == null && Field(cache, "_entries") == null,
                            "One visit allocated the lookup.");
                    }
                    void Read(int expected)
                    {
                        using var tx = engine.GetTransaction();
                        var row = tx.Select<int, int>(name, 1);
                        Check(row.Exists && row.Value == expected, "Unexpected committed value.");
                    }

                    CheckEmpty();
                    Check((long)Field(cache, "_firstAdmissionTag") == 0, "A write recorded a cache visit.");
                    Task.Run(() => Read(123)).GetAwaiter().GetResult();
                    CheckEmpty();
                    Check((long)Field(cache, "_firstAdmissionTag") != 0, "Missing first admission tag.");

                    // All readers compete for the same, not-yet-published lookup.
                    using var start = new ManualResetEventSlim(false);
                    using var ready = new CountdownEvent(8);
                    var readers = Enumerable.Range(0, 8).Select(_ => Task.Factory.StartNew(() =>
                    {
                        ready.Signal();
                        start.Wait();
                        Read(123);
                    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
                    bool readyInTime = ready.Wait(TimeSpan.FromSeconds(15));
                    start.Set();
                    Check(Task.WaitAll(readers, TimeSpan.FromSeconds(15)) && readyInTime, "Readers did not finish.");
                    object entry = CacheOrderProbe.Table(cache).Single();
                    Check(Count(Field(cache, "_entries")) == 1, "Duplicate admission.");
                    Check((long)Property(cache, "RetainedBytes") == reserved + (int)Property(entry, "Weight"),
                        "Admission was charged more than once.");
                    var front = Field(cache, "_hotFront");

                    for (int i = 0; i < 32; i++)
                    {
                        owner.Insert(name, 1, i);
                        owner.Commit();
                        int expected = i;
                        Task.Run(() => Read(expected)).GetAwaiter().GetResult();
                        Check(ReferenceEquals(front, Field(cache, "_hotFront")), "Reallocated a hot front.");
                        Check(Count(Field(cache, "_entries")) == 0 && (long)Property(cache, "RetainedBytes") == reserved,
                            "An obsolete node survived the first visit in a new epoch.");
                    }

                    // Resume an old reader between the fast epoch check and the locked admission.
                    Call(manager, "Admit", cache, Property(entry, "Key"), Property(entry, "Node"));
                    Check(Count(Field(cache, "_entries")) == 0 && (long)Property(cache, "RetainedBytes") == reserved,
                        "Late admission brought a retired epoch back into the cache.");
                    Check(Field(cache, "_admission") == null,
                        "Single-node epochs allocated tag arrays.");
                    owner.Insert(name, 1, 987);
                    owner.Rollback();
                    Task.Run(() => Read(31)).GetAwaiter().GetResult();

                    // Force both layouts and check the same collision rules for every slot.
                    void CheckSlots(object other, bool small)
                    {
                        var exchange = Type("CommittedReadNodeTableCache").GetMethod("ExchangeAdmissionTag", Instance)!
                            .CreateDelegate<Func<long, long>>(other);
                        const int slots = 4096;
                        Parallel.For(0, slots, i =>
                        {
                            long tag = slots + i;
                            Check(exchange(tag) == 0 && exchange(tag) == tag, "Lost a concurrent stamp.");
                        });
                        for (int i = 0; i < slots; i++)
                            Check(exchange(2L * slots + i) == slots + i, "Wrong collision mapping.");
                        Call(manager, "AdvanceEpoch", other, 1L);
                        for (int i = 0; i < slots; i++)
                            Check(exchange(slots + i) == 0, "A stale stamp survived invalidation.");
                        Check(small ? Field(other, "_admission") is long[][] : Field(other, "_admission") is long[],
                            "Unexpected admission layout.");
                    }

                    for (int i = 2; i <= 256; i++)
                        owner.Insert(name, i, i);
                    owner.Commit();
                    object small = Call(manager, "CreateTableCache", tree);
                    try
                    {
                        CheckSlots(small, true);
                        var pages = Field(small, "_admission");
                        owner.Insert(name, 257, 257);
                        owner.Commit();
                        Call(manager, "AdvanceEpoch", small, 2L);
                        Check(ReferenceEquals(pages, Field(small, "_admission")), "Growth replaced published storage.");
                        object large = Call(manager, "CreateTableCache", tree);
                        try { CheckSlots(large, false); }
                        finally { Call(large, "Dispose"); }
                    }
                    finally { Call(small, "Dispose"); }
                    Task.Run(() =>
                    {
                        using var tx = engine.GetTransaction();
                        for (int i = 1; i <= 257; i++)
                            Check(tx.Select<int, int>(name, i).Value == (i == 1 ? 31 : i), "Wrong value after growth.");
                    }).GetAwaiter().GetResult();
                }
                Check((long)Field(manager, "_retainedBytes") == 0, "A primary cache reservation leaked.");
            }
            finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        }
    }

    internal static void NestedReadCacheAllocatesOnDemand()
    {
        foreach (var (disk, memoryRule) in new[] { (false, false), (true, false), (false, true), (true, true) })
        {
            string folder = Folder(nameof(NestedReadCacheAllocatesOnDemand));
            var configuration = new DBreezeConfiguration
            {
                Storage = disk ? DBreezeConfiguration.eStorage.DISK : DBreezeConfiguration.eStorage.MEMORY,
                DBreezeDataFolderName = folder
            };
            if (memoryRule)
                configuration.AlternativeTablesLocations["single"] = string.Empty;
            object manager;
            using (var engine = new DBreezeEngine(configuration))
            {
                manager = Manager(configuration);
                using (var tx = engine.GetTransaction())
                {
                    using var writer = tx.InsertTable("single", 42, 0);
                    writer.Insert(1, 123);
                    tx.Commit();
                    var table = Field(Field(writer, "_tbl"), "table");
                    var cache = Field(table, "CommittedReadNodeCache");
                    Check(Field(cache, "_admission") == null,
                        "Write-only child allocated admission arrays.");
                    Check(Field(cache, "_entries") == null && Field(cache, "_hotFront") == null,
                        "Write-only child allocated a lookup.");

                    using var first = tx.SelectTable("single", 42, 0);
                    Check(first.Select<int, int>(1, true).Value == 123, "First lookup failed.");
                    Check(Field(cache, "_admission") == null && Field(cache, "_entries") == null &&
                        (long)Field(cache, "_firstAdmissionTag") != 0, "One node should take one tag.");
                    using var second = tx.SelectTable("single", 42, 0);
                    Check(second.Select<int, int>(1, true).Value == 123, "Second lookup failed.");
                    Check(Count(Field(cache, "_entries")) == 1, "Second visit did not admit the root.");
                    writer.Insert(1, 456);
                    tx.Commit();
                    Check(first.Select<int, int>(1, true).Value == 456, "Stale value after commit.");
                    Check(Count(Field(cache, "_entries")) == 0, "Old root survived the epoch change.");

                    for (int i = 1; i <= 80; i++)
                    {
                        writer.Insert(1, i);
                        tx.Commit();
                        Check(first.Select<int, int>(1, true).Value == i, "Wrong single-node value.");
                    }
                    Check(Field(cache, "_admission") == null, "One-node epochs accumulated pages.");

                    // Exercise page publication with different readers sharing the same cache.
                    var test = Call(manager, "CreateTableCache", table);
                    try
                    {
                        var exchange = Type("CommittedReadNodeTableCache").GetMethod("ExchangeAdmissionTag", Instance)!
                            .CreateDelegate<Func<long, long>>(test);
                        const int slots = 4096;
                        Parallel.For(0, slots, i =>
                        {
                            long tag = slots + i;
                            Check(exchange(tag) == 0, "Admission slot already occupied.");
                            Check(exchange(tag) == tag, "Lost admission stamp.");
                        });
                        for (int i = 0; i < slots; i++)
                            Check(exchange(2L * slots + i) == slots + i, "Wrong collision mapping.");
                        Call(manager, "AdvanceEpoch", test, 1L);
                        for (int i = 0; i < slots; i++)
                            Check(exchange(slots + i) == 0, "Stale stamp after epoch change.");
                    }
                    finally { Call(test, "Dispose"); }
                }

                // Disposal is also legal for tables that never admitted a node.
                using (var tx = engine.GetTransaction())
                {
                    using var only = tx.InsertTable("single", 43, 0);
                    only.Insert(1, 777);
                    tx.Commit();
                }
            }
            Check((long)Field(manager, "_retainedBytes") == 0, "Nested cache reservation leaked.");
        }
    }

    internal static void EpochChurnReleasesNodes()
    {
        string folder = Folder(nameof(EpochChurnReleasesNodes));
        try
        {
            var configuration = new DBreezeConfiguration { DBreezeDataFolderName = folder };
            using var engine = new DBreezeEngine(configuration);
            string[] keys = Enumerable.Range(0, 1000).Select(_ => Guid.NewGuid().ToString("N")).ToArray();
            using (var tx = engine.GetTransaction()) { foreach (string key in keys) tx.Insert("cache-lifetime", key, new byte[100]); tx.Commit(); }
            Warm(engine, keys);
            object manager = Manager(configuration);
            WeakReference retired = Capture(manager);
            long? warmedHeap = null;
            for (int cycle = 0; cycle < 40; cycle++)
            {
                using (var tx = engine.GetTransaction()) { tx.Insert("cache-lifetime", keys[0], BitConverter.GetBytes(cycle)); tx.Commit(); }
                Warm(engine, keys);
                using var check = engine.GetTransaction();
                Check(BitConverter.ToInt32(check.Select<string, byte[]>("cache-lifetime", keys[0]).Value) == cycle, "A cache hit returned stale data.");
                if ((cycle + 1) % 20 == 0)
                {
                    Collect();
                    long heap = GC.GetTotalMemory(false);
                    Console.WriteLine($"After {cycle + 1} epochs: live heap {heap / 1048576.0:F1} MiB; global entries {CacheOrderProbe.GlobalCount(manager)}.");
                    if (warmedHeap.HasValue)
                        Check(heap <= warmedHeap.Value + 8L * 1024 * 1024,
                            $"Live heap grew from {warmedHeap.Value} to {heap} bytes after another 20 epochs.");
                    warmedHeap = heap;
                }
            }
            Collect();
            Check(!retired.IsAlive, "Retired epoch still roots its committed-read node.");
            foreach (object entry in CacheOrderProbe.Global(manager))
                Check((int)Field(entry, "Removed") == 0, "Global ordering retains removed entries.");
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    internal static void GlobalAndTableEvictionsUnlinkEntries()
    {
        string folder = Folder(nameof(GlobalAndTableEvictionsUnlinkEntries));
        try
        {
            var configuration = new DBreezeConfiguration { DBreezeDataFolderName = folder };
            using var engine = new DBreezeEngine(configuration);
            using (var tx = engine.GetTransaction()) { tx.Insert("cache-lifetime", "key", new byte[100]); tx.Commit(); }
            Warm(engine, new[] { "key" });
            object manager = Manager(configuration);
            object originalTable = Property(CacheOrderProbe.Global(manager).First(), "Table");
            object tree = Field(originalTable, "_tree");
            var tables = new List<object>();
            WeakReference retired = Fill(manager, tree, tables);
            Collect();
            Check(!retired.IsAlive, "Capacity eviction still roots a removed node.");
            int active = Count(Field(originalTable, "_entries"));
            foreach (object table in tables)
            {
                int entries = Count(Field(table, "_entries"));
                Check(CacheOrderProbe.Table(table).Length == entries, "Table FIFO retains globally or locally evicted entries.");
                Check((long)Property(table, "RetainedBytes") <= 8L * 1024 * 1024, "Table cache exceeded its budget.");
                active += entries;
            }
            Check(CacheOrderProbe.GlobalCount(manager) == active, "Global FIFO retains locally evicted entries.");
            Check((long)Field(manager, "_retainedBytes") <= 64L * 1024 * 1024, "Manager exceeded its budget.");
            foreach (object table in tables) Call(table, "Dispose");
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Fill(object manager, object tree, List<object> tables)
    {
        WeakReference retired = null;
        for (int tableIndex = 0; tableIndex < 12; tableIndex++)
        {
            object table = Call(manager, "CreateTableCache", tree); tables.Add(table);
            for (ulong index = 0; index < 5000; index++)
            {
                object node = Activator.CreateInstance(Type("CommittedReadNode"), Instance, null, new object[] { index, 0, new ulong[257] }, null)!;
                retired ??= new WeakReference(node);
                object key = Activator.CreateInstance(Type("CommittedReadNodeCacheKey"), Instance, null, new object[] { 0L, index }, null)!;
                Call(manager, "Admit", table, key, node);
            }
        }
        return retired;
    }

    internal static void EngineDisposeReleasesNodes()
    {
        string folder = Folder(nameof(EngineDisposeReleasesNodes));
        try
        {
            var configuration = new DBreezeConfiguration { DBreezeDataFolderName = folder };
            var (manager, retired) = DisposeEngine(configuration);
            Collect();
            Check(!retired.IsAlive, "Disposed table still roots read nodes through its manager.");
            Check(CacheOrderProbe.GlobalCount(manager) == 0, "Disposed engine retains global cache entries.");
            Check((long)Field(manager, "_retainedBytes") == 0, "Disposed engine still accounts cache bytes.");
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (object Manager, WeakReference Retired) DisposeEngine(DBreezeConfiguration configuration)
    {
        using var engine = new DBreezeEngine(configuration);
        using (var tx = engine.GetTransaction()) { tx.Insert("cache-lifetime", "key", new byte[100]); tx.Commit(); }
        Warm(engine, new[] { "key" });
        object manager = Manager(configuration);
        return (manager, Capture(manager));
    }
}
