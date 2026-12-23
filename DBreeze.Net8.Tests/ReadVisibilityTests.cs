using DBreeze;
using DBreeze.Exceptions;
using DBreeze.Storage.RemoteInstance;

internal static class ReadVisibilityTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static string Folder(string root) =>
        Directory.CreateDirectory(Path.Combine(root, nameof(ReadVisibilityTests), Guid.NewGuid().ToString("N"))).FullName;

    private sealed class Loopback(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] request) => handler.ParseProtocol(request);
    }

    internal static void LiveNestedReads(string root)
    {
        foreach (var storage in new[] { DBreezeConfiguration.eStorage.MEMORY,
            DBreezeConfiguration.eStorage.DISK, DBreezeConfiguration.eStorage.RemoteInstance })
        {
            bool remote = storage == DBreezeConfiguration.eStorage.RemoteInstance;
            using var handler = remote ? new RemoteTablesHandler(Folder(root)) : null;
            var config = new DBreezeConfiguration
            {
                Storage = storage,
                DBreezeDataFolderName = remote ? "nested" : Folder(root),
                RICommunicator = remote ? new Loopback(handler) : null
            };
            using DBreezeEngine engine = remote ? new DBreezeRemoteEngine(config) : new DBreezeEngine(config);
            foreach (bool grow in new[] { false, true })
            {
                string name = grow ? "grow" : "stable";
                using (var seed = engine.GetTransaction())
                {
                    seed.InsertTable<byte>(name, 42, 0).Insert(1, "a").Insert(2, "b").Insert(7, "c");
                    seed.Commit();
                }

                using var read = engine.GetTransaction();
                using var child = read.SelectTable<byte>(name, 42, 0);
                using var peer = read.SelectTable<byte>(name, 42, 0);
                peer.ValuesLazyLoadingIsOn = false;
                var loaded = peer.Select<int, string>(1);
                Check(loaded.Value == "a" && child.Select<int, string>(7).Exists, "Missing initial row.");

                foreach (bool commit in new[] { false, true })
                {
                    // There is no overlap between the writes and the assertions below.
                    Task.Factory.StartNew(() =>
                    {
                        using var tx = engine.GetTransaction();
                        var writer = tx.InsertTable<byte>(name, 42, 0);
                        writer.Insert(1, "x").RemoveKey(2);
                        writer.Insert(3, "d").Insert(7, "longer").Insert(8, "e").Insert(-1, "f");
                        if (grow) tx.InsertTable<byte>(name, 42, 2).Insert(14, "new slot");
                        if (commit) tx.Commit(); else tx.Rollback();
                    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)
                        .WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();

                    int[] keys = commit ? new[] { -1, 1, 3, 7, 8 } : new[] { 1, 2, 7 };
                    foreach (var current in new[] { child, peer })
                    {
                        bool scoped = current == peer;
                        Check(current.Select<int, string>(2, scoped).Exists == !commit,
                            $"{storage} stale removal after commit={commit}, grow={grow}.");
                        Check(current.Select<int, string>(3, scoped).Value == (commit ? "d" : null),
                            "New key not visible.");
                        Check(current.Select<int, string>(7, scoped).Value == (commit ? "longer" : "c"),
                            "Wrong relocated value.");
                        Check(current.Select<int, string>(-1, scoped).Exists == commit, "Wrong root branch.");
                        Check(current.Count() == (ulong)keys.Length, "Wrong nested count.");
                        Check(current.SelectForward<int, string>().Select(r => r.Key).SequenceEqual(keys),
                            "Wrong nested scan.");
                        Check(keys.All(k => current.Select<int, string>(k, scoped).Exists),
                            "Nested point reads disagree with scan.");
                    }
                    Check(loaded.Value == "a", "Replaced a previously read value.");
                }
            }
        }
    }

    internal static void RollbackRestoresNestedAddress(string root)
    {
        foreach (bool disk in new[] { false, true })
        {
            string path = Folder(root);
            using (var db = new DBreezeEngine(new DBreezeConfiguration
            {
                Storage = disk ? DBreezeConfiguration.eStorage.DISK : DBreezeConfiguration.eStorage.MEMORY,
                DBreezeDataFolderName = path
            }))
            {
                using (var tx = db.GetTransaction())
                {
                    tx.SynchronizeTables("orders", "audit");
                    using var child = tx.InsertTable("orders", 42, 0);
                    using var other = tx.InsertTable("orders", 42, 1);
                    child.Insert(1, 11);
                    other.Insert(1, 22);
                    tx.Commit();

                    for (int attempt = 0; attempt < 2; attempt++)
                    {
                        child.Insert(3, 333);
                        tx.InsertTable("orders", 42, 2).Insert(11, 11);
                        tx.InsertTable("orders", 42, 9).Insert(12, 12);
                        Task.Factory.StartNew(() =>
                        {
                            using var read = db.GetTransaction();
                            using var visible = read.SelectTable("orders", 42, 0);
                            Check(visible.Select<int, int>(1).Value == 11, "Lost committed slot during move.");
                            Check(!visible.Select<int, int>(3).Exists, "Published a draft during move.");
                        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)
                            .WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
                        tx.Rollback();
                        Check(!child.Select<int, int>(3).Exists, "Draft survived rollback.");
                    }

                    child.Insert(-1, 99);
                    other.Insert(-2, 88);
                    tx.Insert("audit", 1, 42);
                    tx.Commit();
                }
                Verify(db);
            }
            if (disk)
            {
                using var reopened = new DBreezeEngine(path);
                Verify(reopened);
            }
        }

        static void Verify(DBreezeEngine db)
        {
            using var tx = db.GetTransaction();
            using var low = tx.SelectTable("orders", 42, 0);
            using var high = tx.SelectTable("orders", 42, 1);
            Check(low.Count() == 2 && low.Select<int, int>(1).Value == 11 &&
                low.Select<int, int>(-1).Value == 99, "Lost lower slot after rollback and retry.");
            Check(high.Count() == 2 && high.Select<int, int>(1).Value == 22 &&
                high.Select<int, int>(-2).Value == 88, "Lost higher slot after rollback and retry.");
            Check(tx.SelectTable("orders", 42, 2).Count() == 0 && tx.SelectTable("orders", 42, 9).Count() == 0,
                "Rolled back slots were published.");
            Check(tx.Select<int, int>("audit", 1).Value == 42, "Missing companion write.");
        }
    }

    internal static void RollbackRestoresLateNestedAddress(string root)
    {
        foreach (bool disk in new[] { false, true })
        {
            string path = Folder(root);
            using (var db = new DBreezeEngine(new DBreezeConfiguration
            {
                Storage = disk ? DBreezeConfiguration.eStorage.DISK : DBreezeConfiguration.eStorage.MEMORY,
                DBreezeDataFolderName = path
            }))
            {
                foreach (string name in new[] { "late", "closed", "reader" })
                {
                    using (var seed = db.GetTransaction())
                    {
                        using var first = seed.InsertTable(name, 42, 0);
                        using var second = seed.InsertTable(name, 42, 1);
                        first.Insert(1, 11);
                        second.Insert(1, 12);
                        seed.Commit();
                    }

                    using var tx = db.GetTransaction();
                    var previous = name == "closed" ? tx.InsertTable(name, 42, 0) : null;
                    using (var high = tx.InsertTable(name, 42, 2))
                    {
                        if (name == "late")
                            high.Insert(9, 9);
                    }
                    previous?.Dispose();

                    using var opened = new ManualResetEventSlim();
                    using var release = new ManualResetEventSlim();
                    Task reader = name == "reader" ? Task.Factory.StartNew(() =>
                    {
                        using var other = db.GetTransaction();
                        using var visible = other.SelectTable(name, 42, 0);
                        Check(visible.Select<int, int>(1).Value == 11, "Lost original slot during expansion.");
                        opened.Set();
                        Check(release.Wait(TimeSpan.FromSeconds(30)), "Writer did not finish.");
                        Check(visible.Select<int, int>(-1).Value == 99, "Reader kept a separate tree.");
                    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default) : null;
                    try
                    {
                        if (reader != null)
                            Check(opened.Wait(TimeSpan.FromSeconds(30)), "Reader did not open the slot.");
                        using var child = tx.InsertTable(name, 42, 0);
                        child.Insert(3, 33);
                        using var more = tx.InsertTable(name, 42, 4);
                        more.Insert(5, 5);
                        tx.Rollback();
                        Check(!child.Select<int, int>(3).Exists, "Draft survived second move.");
                        child.Insert(-1, 99);
                        tx.Commit();
                    }
                    finally
                    {
                        release.Set();
                        reader?.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
                    }
                }
                Verify(db);
            }
            if (disk)
            {
                using var reopened = new DBreezeEngine(path);
                Verify(reopened);
            }
        }

        static void Verify(DBreezeEngine db)
        {
            using var tx = db.GetTransaction();
            foreach (string name in new[] { "late", "closed", "reader" })
            {
                using var slot = tx.SelectTable(name, 42, 0);
                using var sibling = tx.SelectTable(name, 42, 1);
                Check(slot.Count() == 2 && slot.Select<int, int>(1).Value == 11 &&
                    slot.Select<int, int>(-1).Value == 99, "Late handle lost its committed write.");
                Check(sibling.Select<int, int>(1).Value == 12 && tx.SelectTable(name, 42, 2).Count() == 0 &&
                    tx.SelectTable(name, 42, 4).Count() == 0, "Rollback damaged adjacent slots.");
            }
        }
    }

    internal static void FreshSelectAfterRecreation(string root)
    {
        foreach (var storage in new[] { DBreezeConfiguration.eStorage.MEMORY,
            DBreezeConfiguration.eStorage.DISK, DBreezeConfiguration.eStorage.RemoteInstance })
        {
            bool remote = storage == DBreezeConfiguration.eStorage.RemoteInstance;
            using var handler = remote ? new RemoteTablesHandler(Folder(root)) : null;
            var config = new DBreezeConfiguration
            {
                Storage = storage,
                DBreezeDataFolderName = remote ? "visibility" : Folder(root),
                RICommunicator = remote ? new Loopback(handler) : null
            };
            using DBreezeEngine engine = remote ? new DBreezeRemoteEngine(config) : new DBreezeEngine(config);
            foreach (bool commit in new[] { false, true })
            {
                string name = commit ? "commit" : "rollback";
                using var tx = engine.GetTransaction();
                tx.Insert(name, 1, 11);
                tx.Commit();
                Check(tx.Select<int, int>(name, 1, true).Exists, "Missing initial row.");
                tx.RemoveAllKeys(name, false);
                Check(tx.Select<int, int>(name, 1, true).Value == 11, "Logical clear changed committed visibility.");
                tx.Rollback();
                var old = tx.Select<int, int>(name, 1, true);
                Check(old.Exists, "Rollback lost the old row.");
                // Old rows are checked against the storage timestamp, independently of the read cache.
                var start = DateTime.UtcNow;
                Check(SpinWait.SpinUntil(() => DateTime.UtcNow > start, 1000), "Clock did not advance.");
                for (int i = 2; i <= 3; i++)
                {
                    tx.RemoveAllKeys(name, true);
                    Check(!tx.Select<int, int>(name, 1, true).Exists, "Reused an obsolete read root.");
                    tx.Insert(name, i, 11 * i);
                    Check(tx.Select<int, int>(name, i).Value == 11 * i, "Missing draft row.");
                    Check(!tx.Select<int, int>(name, i, true).Exists, "Published a draft too soon.");
                    Check(!tx.SelectForward<int, int>(name, true).Any(), "Stale cursor after recreation.");
                }
                try
                {
                    _ = old.Value;
                    throw new InvalidOperationException("Recreation allowed a lazy read through an old pointer.");
                }
                catch (DBreezeException ex) when (ex.Message.StartsWith("Table was changed", StringComparison.Ordinal)) { }

                if (commit) tx.Commit(); else tx.Rollback();
                Check(tx.Count(name) == (commit ? 1UL : 0UL), "Unexpected row count after recreation.");
                Check(tx.Select<int, int>(name, 3, true).Exists == commit, "Wrong state after completion.");
                Check(!tx.Select<int, int>(name, 1, true).Exists, "Physical recreation restored removed data.");
            }
        }
    }

    internal static void WriterPointReads(string root)
    {
        foreach (bool disk in new[] { false, true })
            WriterPointReads(root, disk);
        WriterPointReads(root, disk: true, memoryRule: true);
        WriterPointReads(root, disk: false, memoryRule: true);
    }

    private static void WriterPointReads(string root, bool disk, bool memoryRule = false)
    {
        string path = Folder(root);
        var config = new DBreezeConfiguration
        {
            DBreezeDataFolderName = path,
            Storage = disk ? DBreezeConfiguration.eStorage.DISK : DBreezeConfiguration.eStorage.MEMORY
        };
        if (memoryRule)
            config.AlternativeTablesLocations["*"] = string.Empty;
        using (var engine = new DBreezeEngine(config))
        {
            foreach (bool lazy in new[] { true, false })
            {
                string name = lazy ? "lazy" : "eager";
                using var tx = engine.GetTransaction();
                tx.SynchronizeTables(name, "side");
                tx.ValuesLazyLoadingIsOn = lazy;
                for (int i = 0; i < 2048; i++)
                    tx.Insert(name, i, i + 1);
                tx.Insert("side", name, "ready");
                tx.Commit();

                for (int i = 0; i < 2048; i++)
                {
                    int key = i * 701 % 2048;
                    Check(tx.Select<int, int>(name, key).Value == key + 1, "Wrong committed value.");
                }
                var held = tx.Select<int, int>(name, 23);
                var scope = tx.Select<int, int>(name, 23, true);
                tx.Insert(name, 23, 99);
                tx.RemoveKey(name, 42);
                Check(held.Value == (lazy ? 99 : 24), "Deferred writer read lost its original visibility.");
                Check(scope.Value == 24, "Draft seen through the read scope.");
                Check(tx.Select<int, int>(name, 23).Value == 99, "Draft overwrite not visible.");
                Check(!tx.Select<int, int>(name, 42).Exists, "Draft removal not visible.");
                Check(tx.Select<int, int>(name, 42, true).Value == 43, "Draft removal leaked into scope.");
                tx.Rollback();
                Check(tx.Select<int, int>(name, 23).Value == 24, "Old path retained after rollback.");
                Check(tx.Select<int, int>(name, 42).Value == 43, "Removal survived rollback.");
                tx.Insert(name, 42, 44);
                tx.Commit();
                Check(tx.Select<int, int>(name, 42).Value == 44, "Old path retained after new commit.");
            }
            CheckTerminalPointers(engine);
        }
        if (!disk || memoryRule) return;
        using var reopened = new DBreezeEngine(path);
        using var read = reopened.GetTransaction();
        foreach (string name in new[] { "lazy", "eager" })
            Check(read.Count(name) == 2048 && read.Select<int, int>(name, 42).Value == 44,
                "Wrong data after reopening.");
    }

    private static void CheckTerminalPointers(DBreezeEngine engine)
    {
        foreach (bool switchBranch in new[] { false, true })
        {
            const string prefix = "ab";
            string name = switchBranch ? "other" : "same";
            using var tx = engine.GetTransaction();
            foreach (string key in new[] { "", prefix, "abc", "cd", "cde" })
                tx.Insert(name, key, new byte[32]);
            tx.Commit();
            var empty = tx.Select<string, byte[]>(name, "");
            var saved = tx.Select<string, byte[]>(name, prefix);
            if (switchBranch)
                Check(tx.Select<string, byte[]>(name, "cde").Exists, "Missing second branch.");
            tx.Insert(name, "", new byte[513]);
            tx.Insert(name, prefix, new byte[513]);
            Check(empty.Value.Length == 513, "Empty key lost its writer pointer.");
            Check(saved.Value.Length == (switchBranch ? 32 : 513), "Prefix pointer lifetime changed.");
            tx.Rollback();
        }
    }

    internal static void DirectReadContracts(string root)
    {
        foreach (var storage in new[] { DBreezeConfiguration.eStorage.MEMORY,
            DBreezeConfiguration.eStorage.DISK, DBreezeConfiguration.eStorage.RemoteInstance })
        {
            bool remote = storage == DBreezeConfiguration.eStorage.RemoteInstance;
            using var handler = remote ? new RemoteTablesHandler(Folder(root)) : null;
            var config = new DBreezeConfiguration
            {
                Storage = storage,
                DBreezeDataFolderName = remote ? "direct" : Folder(root),
                RICommunicator = remote ? new Loopback(handler) : null
            };
            using DBreezeEngine engine = remote ? new DBreezeRemoteEngine(config) : new DBreezeEngine(config);
            foreach (bool nested in new[] { false, true })
            {
                DirectLinks(engine, nested);
                foreach (bool lazy in new[] { false, true })
                    DirectTiming(engine, nested, lazy);
            }
        }
    }

    private static void DirectLinks(DBreezeEngine engine, bool nested)
    {
        string name = nested ? "links-child" : "links";
        byte[][] keys = { Array.Empty<byte>(), new byte[] { 1 }, new byte[105], new byte[4097] };
        byte[][] values = { null, Array.Empty<byte>(), new byte[] { 3 }, new byte[8193] };
        values[3][^1] = 77;
        foreach (bool writing in new[] { true, false })
        {
            using var tx = engine.GetTransaction();
            using var child = nested ? (writing ? tx.InsertTable(name, 0, 0) : tx.SelectTable(name, 0, 0)) : null;
            if (writing)
            {
                for (int i = 0; i < keys.Length; i++)
                    if (nested) child.Insert(keys[i], values[i]);
                    else tx.Insert(name, keys[i], values[i]);
            }
            foreach (bool lazy in new[] { true, false })
            {
                tx.ValuesLazyLoadingIsOn = lazy;
                if (nested) child.ValuesLazyLoadingIsOn = lazy;
                DBreeze.DataTypes.Row<byte[], byte[]> Read(byte[] p) => nested
                    ? child.SelectDirect<byte[], byte[]>(p) : tx.SelectDirect<byte[], byte[]>(name, p);

                Check(!Read(null).Exists && !Read(Array.Empty<byte>()).Exists, "Empty link accepted.");
                for (byte i = 0; i < 64; i++)
                    Check(!Read(new byte[] { i }).Exists, "Root byte accepted as a direct record.");
                Check(!Read(new byte[8]).Exists && !Read(new byte[] { 1, 0, 0, 0, 0, 0, 0, 0, 64 }).Exists,
                    "Zero or out-of-range direct link accepted.");
                for (int i = 0; i < keys.Length; i++)
                {
                    byte[] link = (nested ? child.Select<byte[], byte[]>(keys[i])
                        : tx.Select<byte[], byte[]>(name, keys[i])).LinkToValue;
                    Check(link.Length == 8, "Unexpected link width.");
                    foreach (var input in new[] { link.ToArray(), link.SkipWhile(b => b == 0).ToArray(),
                        new byte[4].Concat(link).ToArray() })
                    {
                        var row = Read(input);
                        Array.Clear(input);
                        Check(row.Exists && row.LinkToValue.SequenceEqual(link) && row.Key.SequenceEqual(keys[i]),
                            "Direct link was misread or aliased the supplied array.");
                        byte[] value = row.Value;
                        Check(values[i] == null ? value == null : value != null && value.SequenceEqual(values[i]),
                            "Wrong direct value.");
                    }
                }
            }
            if (writing) tx.Commit();
        }
    }

    private static void DirectTiming(DBreezeEngine engine, bool nested, bool lazy)
    {
        string name = "timing" + nested + lazy;
        void Write(int value)
        {
            using var tx = engine.GetTransaction();
            using var child = nested ? tx.InsertTable(name, 0, 0) : null;
            if (nested) child.Insert(1, value);
            else tx.Insert(name, 1, value);
            tx.Commit();
        }

        Write(11);
        DBreeze.DataTypes.Row<int, int> unopened;
        using (var tx = engine.GetTransaction())
        {
            // The child has its own setting, independent of the transaction.
            tx.ValuesLazyLoadingIsOn = nested ? !lazy : lazy;
            using var child = nested ? tx.SelectTable(name, 0, 0) : null;
            if (nested) child.ValuesLazyLoadingIsOn = lazy;
            DBreeze.DataTypes.Row<int, int> Select() => nested ? child.Select<int, int>(1) : tx.Select<int, int>(name, 1);
            var point = Select();
            byte[] link = point.LinkToValue;
            DBreeze.DataTypes.Row<int, int> Direct() => nested
                ? child.SelectDirect<int, int>(link) : tx.SelectDirect<int, int>(name, link);
            var cached = Select();
            var partial = Select();
            var direct = Direct();
            unopened = Direct();
            Check(cached.Value == 11 && partial.GetValuePart(0, 1).Length == 1, "Missing initial value.");
            Task.Factory.StartNew(() => Write(12), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default)
                .WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
            var current = Select();
            Check(current.LinkToValue.SequenceEqual(link) && current.Value == 12 && Direct().Value == 12,
                "The test requires an in-place committed update.");
            Check(point.Value == (lazy ? 12 : 11) && partial.Value == point.Value && cached.Value == 11,
                "First Value access or partial read changed visibility.");
            Check(direct.Value == (nested && lazy ? 12 : 11), "Direct read ignored its loading mode.");
        }
        if (!nested || !lazy)
            Check(unopened.Value == 11, "An eager direct read did not retain the value.");
        else
        {
            try { _ = unopened.Value; }
            catch (DBreeze.Exceptions.DBreezeException) { return; }
            throw new InvalidOperationException("An unloaded direct value outlived its transaction.");
        }
    }

    internal static void DirectTruncatedValue(string root)
    {
        foreach (var storage in new[] { DBreezeConfiguration.eStorage.MEMORY, DBreezeConfiguration.eStorage.DISK })
        {
            using var engine = new DBreezeEngine(new DBreezeConfiguration
            {
                Storage = storage, DBreezeDataFolderName = Folder(root)
            });
            foreach (bool nested in new[] { false, true })
            {
                string name = nested ? "short-child" : "short";
                using (var seed = engine.GetTransaction())
                {
                    if (nested) seed.InsertTable(name, 0, 0).Insert(1, 2);
                    else seed.Insert(name, 1, 2);
                    seed.Commit();
                }
                byte[] link = new byte[8];
                foreach (bool writing in new[] { true, false })
                {
                    using var tx = engine.GetTransaction();
                    using var child = nested ? (writing ? tx.InsertTable(name, 0, 0) : tx.SelectTable(name, 0, 0)) : null;
                    if (writing)
                    {
                        // Synthetic tail with a complete key but only one of two declared bytes.
                        byte[] bytes = Convert.FromHexString("0000000200000002CCDDEE");
                        byte[] block = nested ? child.InsertDataBlock(null, bytes) : tx.InsertDataBlock(name, null, bytes);
                        ulong address = System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(block) + 1;
                        System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(link, address);
                    }
                    foreach (bool lazy in new[] { false, true })
                    {
                        if (nested) child.ValuesLazyLoadingIsOn = lazy;
                        bool returned = false;
                        try
                        {
                            var row = nested ? child.SelectDirect<byte[], byte[]>(link)
                                : tx.SelectDirect<byte[], byte[]>(name, link);
                            returned = true;
                            _ = row.Value;
                        }
                        catch (InvalidOperationException ex) when (ex.Message == "Truncated direct record value.")
                        {
                            Check(returned == (nested && lazy), "Truncated value failed in the wrong phase.");
                            continue;
                        }
                        throw new InvalidOperationException("Short payload accepted as a complete direct value.");
                    }
                    if (writing) tx.Commit();
                }
            }
        }
    }
}
