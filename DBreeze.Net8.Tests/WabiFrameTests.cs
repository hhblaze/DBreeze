using System.Buffers.Binary;
using DBreeze;
using DBreeze.TextSearch;
using DBreeze.Transactions;
using DBreeze.Utils;
using Mode = DBreeze.DBreezeConfiguration.eStorage;

internal static class WabiFrameTests
{
    internal static void Run(string root)
    {
        foreach (bool encrypted in new[] { false, true })
        {
            string path = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
            using var db = Open(path, encrypted, Mode.MEMORY);
            foreach (string kind in new[] { "short", "null", "zero-block", "zero-slot", "missing-block",
                "missing-slot", "truncated", "one", "protocol", "flag" })
                Invalid(db, kind, encrypted);
            foreach (string kind in new[] { "empty", "header", "tail", "gzip" })
                Valid(db, kind, encrypted);

            QueryBlockLifetime(db, encrypted, 128);
            QueryBlockLifetime(db, encrypted, 100000);
            Deferred(path, encrypted);
            using (var disk = Open(path, encrypted, Mode.DISK))
            {
                QueryBlockLifetime(disk, encrypted, 128);
                QueryBlockLifetime(disk, encrypted, 100000);
                Invalid(disk, "truncated", encrypted);
                Valid(disk, "gzip", encrypted);
            }
            using var reopened = Open(path, encrypted, Mode.DISK);
            using var read = reopened.GetTransaction();
            ExpectPriorRows(read, "truncated");
            Assert(Hits(read, "gzip") == "2,1" && Hits(read, "truncated", false, "blue") == "1");
        }
    }

    private static DBreezeEngine Open(string path, bool encrypted, Mode mode) =>
        new(new DBreezeConfiguration
        {
            Storage = mode, DBreezeDataFolderName = path,
            TextSearchConfig = new DBreezeConfiguration.TextSearchConfiguration
            {
                UseTextEncryptor = encrypted, TextEncryptor = new WabiStreamCrypto(new byte[16], new byte[16]),
                MaximalWordSize = 5, QuantityOfWordsInBlock = 1, MinimalBlockReservInBytes = 128
            }
        });

    // Keep an unrelated term in its own block. Locate red by its actual stored key.
    private static byte[] Seed(DBreezeEngine db, string table, bool encrypted)
    {
        using (var write = db.GetTransaction())
        {
            write.TextInsert(table, [1], "", "red blue");
            write.Commit();
        }
        byte[] key = encrypted ? new WabiStreamCrypto(new byte[16], new byte[16]).TextEncrypt("red") : "red"u8.ToArray();
        using var tx = db.GetTransaction();
        var words = tx.InsertTable<byte>(table, 20, 0);
        byte[] link = words.Select<byte[], byte[]>(key).Value;
        uint block = BinaryPrimitives.ReadUInt32BigEndian(link);
        Assert(block > 0 && BinaryPrimitives.ReadUInt32BigEndian(link.AsSpan(4)) == 1);
        byte[] map = [1, 0, 2];
        switch (table)
        {
            case "short": link = link[..4]; break;
            case "null": link = null; break;
            case "zero-block": link.AsSpan(0, 4).Clear(); break;
            case "zero-slot": link.AsSpan(4).Clear(); break;
            case "missing-block": link[3] = 9; break;
            case "missing-slot": link[7] = 9; break;
            case "one": map = [1]; break;
            case "protocol": map = [2, 0, 2]; break;
            case "flag": map = [1, 2, 2]; break;
            case "empty": map = []; break;
            case "header": map = [1, 0]; break;
            case "gzip": map = [1, 1, .. Compression.GZip_Compress([2])]; break;
            case "tail": link = [.. link, 55, 66, 77]; break;
            case "truncated": break;
            default: throw new ArgumentException(table);
        }
        words.Insert<byte[], byte[]>(key, link);
        byte[] zipped = Compression.GZip_Compress([1, (byte)map.Length, .. map]);
        byte[] stored = [0, 0, 0, 0, .. zipped];
        int length = zipped.Length + (table == "truncated" ? 1 : 0);
        BinaryPrimitives.WriteInt32BigEndian(stored, length ^ int.MinValue);
        tx.InsertTable<byte>(table, 10, 0).Insert<uint, byte[]>(block, stored);
        tx.Commit();
        return key;
    }

    private static string Hits(Transaction tx, string table, bool prefix = false, string word = "red")
    {
        var search = tx.TextSearch(table);
        SBlock query = prefix ? search.BlockOr(word, "") : search.BlockAnd("", word);
        return string.Join(",", query.GetDocumentIDs().Select(k => k[0]));
    }

    private static void ExpectPriorRows(Transaction tx, string table)
    {
        Assert(tx.SelectTable<byte>(table, 1, 0).Count() == 1);
        Assert(tx.SelectTable<byte>(table, 3, 0).Count() == 1);
        Assert(tx.Count("copy-" + table) == 0);
    }

    private static void Invalid(DBreezeEngine db, string table, bool encrypted)
    {
        Seed(db, table, encrypted);
        using var tx = db.GetTransaction();
        tx.SynchronizeTables(table, "side", "copy-" + table, "usable");
        Expect<InvalidDataException>(() => Hits(tx, table));
        Expect<InvalidDataException>(() => Hits(tx, table, true));
        Assert(Hits(tx, table, false, "blue") == "1");
        tx.Insert("side", table, 1);
        tx.TextInsert(table, [2], "", "red blue");
        Expect<InvalidDataException>(tx.Commit);
        Expect<InvalidOperationException>(tx.Commit);
        tx.Rollback();
        Assert(!tx.Select<string, int>("side", table).Exists);
        if (!encrypted)
        {
            Expect<InvalidDataException>(() => tx.Support_Migration_EncryptTextSearchTable(table, "copy-" + table));
            Expect<InvalidOperationException>(tx.Commit);
            tx.Rollback();
        }
        ExpectPriorRows(tx, table);
        tx.TextInsert("usable", [1], "", "fresh");
        tx.Commit();
        Assert(Hits(tx, "usable", false, "fresh") == "1");
    }

    private static void QueryBlockLifetime(DBreezeEngine db, bool encrypted, int capacity)
    {
        string table = "cache-" + capacity;
        byte[] key = encrypted ? new WabiStreamCrypto(new byte[16], new byte[16]).TextEncrypt("red") : "red"u8.ToArray();
        uint block;
        using (var seed = db.GetTransaction())
        {
            seed.TextInsert(table, [1], "", "red blue");
            seed.TextInsert(table, [2], "", "blue");
            seed.Commit();
            var link = seed.SelectTable<byte>(table, 20, 0).Select<byte[], byte[]>(key).Value;
            block = BinaryPrimitives.ReadUInt32BigEndian(link);
            Assert(BinaryPrimitives.ReadUInt32BigEndian(link.AsSpan(4)) == 1);
        }

        byte[] Frame(byte mask)
        {
            var bytes = new byte[capacity];
            byte[] zipped = Compression.GZip_Compress([1, 3, 1, 0, mask]);
            BinaryPrimitives.WriteInt32BigEndian(bytes, zipped.Length ^ int.MinValue);
            zipped.CopyTo(bytes, 4);
            return bytes;
        }
        void Replace(byte[] contents, bool commit = true)
        {
            Task.Run(() =>
            {
                using var writer = db.GetTransaction();
                writer.InsertTable<byte>(table, 10, 0).Insert(block, contents);
                if (commit) writer.Commit(); else writer.Rollback();
            }).GetAwaiter().GetResult();
        }
        static object Cache(Transaction tx)
        {
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            object handler = typeof(Transaction).GetField("tsh", flags).GetValue(tx);
            return handler?.GetType().GetField("_queryBlock", flags).GetValue(handler);
        }

        byte[] initial = Frame(2), next = Frame(4);
        Assert(initial.AsSpan(0, 4).SequenceEqual(next.AsSpan(0, 4)));
        Replace(initial);
        using var tx = db.GetTransaction();
        Assert(Hits(tx, table) == "1");
        object cached = Cache(tx);
        Assert(cached != null && Hits(tx, table) == "1" && ReferenceEquals(cached, Cache(tx)));
        Replace(next, false);
        Assert(Hits(tx, table) == "1");
        Replace(next);
        Assert(Hits(tx, table) == "2" && !ReferenceEquals(cached, Cache(tx)));
        Assert(Hits(tx, table, false, "blue") == "2,1");
        Assert(Hits(tx, table) == "2");
        byte[] invalid = (byte[])next.Clone();
        BinaryPrimitives.WriteInt32BigEndian(invalid, capacity ^ int.MinValue);
        Replace(invalid);
        Expect<InvalidDataException>(() => Hits(tx, table));
        Replace(initial);
        Assert(Hits(tx, table) == "1");
        tx.Commit();
        Assert(Cache(tx) == null && Hits(tx, table) == "1");
        tx.Rollback();
        Assert(Cache(tx) == null && Hits(tx, table) == "1");
        tx.Dispose();
        Assert(Cache(tx) == null);
    }

    private static void Deferred(string path, bool encrypted)
    {
        const string table = "later";
        using (var db = Open(path, encrypted, Mode.DISK))
        {
            using (var tx = db.GetTransaction())
            {
                tx.TextInsert(table, [1], "", "red");
                tx.Commit();
            }

            byte[] saved;
            using (var tx = db.GetTransaction())
            {
                var blocks = tx.InsertTable<byte>(table, 10, 0);
                saved = blocks.Select<uint, byte[]>(1).Value;
                blocks.Insert<uint, byte[]>(1, saved[..3]);
                tx.Commit();
            }

            var failure = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
            db.BackgroundTasksExternalNotifier = (name, value) =>
            {
                if (name == "TextDefferedIndexingHasFailed" && value is Exception e)
                    failure.TrySetResult(e);
            };
            using (var tx = db.GetTransaction())
            {
                tx.TextInsert(table, [2], "", "red", true);
                tx.Commit();
            }
            Assert(failure.Task.Wait(TimeSpan.FromSeconds(15)) && failure.Task.Result is InvalidDataException);
            using (var tx = db.GetTransaction())
            {
                var blocks = tx.InsertTable<byte>(table, 10, 0);
                Assert(blocks.Select<uint, byte[]>(1).Value.Length == 3);
                Assert(tx.SelectTable<byte>(table, 3, 0).Select<byte[], byte[]>([128, 0, 0, 2, 1]).Exists);
                // Restore the exact block saved before the deferred edit.
                blocks.Insert<uint, byte[]>(1, saved);
                tx.Commit();
            }
        }
        using var reopened = Open(path, encrypted, Mode.DISK);
        Assert(SpinWait.SpinUntil(() =>
        {
            using var tx = reopened.GetTransaction();
            return Hits(tx, table) == "2,1";
        }, TimeSpan.FromSeconds(15)));
    }

    private static void Valid(DBreezeEngine db, string table, bool encrypted)
    {
        byte[] key = Seed(db, table, encrypted);
        bool empty = table is "empty" or "header";
        using var tx = db.GetTransaction();
        tx.SynchronizeTables(table, "copy-" + table);
        Assert(Hits(tx, table) == (empty ? "" : "1"));
        if (!encrypted)
        {
            tx.Support_Migration_EncryptTextSearchTable(table, "copy-" + table);
            tx.Commit();
            Assert(Hits(tx, "copy-" + table) == (empty ? "" : "1"));
        }
        tx.TextInsert(table, [2], "", "red");
        tx.Commit();
        Assert(Hits(tx, table, true) == (empty ? "2" : "2,1"));
        if (table == "tail")
            Assert(tx.SelectTable<byte>(table, 20, 0).Select<byte[], byte[]>(key).Value.AsSpan(8).SequenceEqual(new byte[] { 55, 66, 77 }));
    }

    private static void Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}");
    }

    private static void Assert(bool condition, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!condition) throw new Exception($"WABI framing, line {line}");
    }
}