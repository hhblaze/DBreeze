using DBreeze;
using DBreeze.DataTypes;
using DBreeze.Exceptions;
using DBreeze.LianaTrie;
using DBreeze.Storage;
using DBreeze.Storage.RemoteInstance;
using DBreeze.Transactions;
using Mode = DBreeze.DBreezeConfiguration.eStorage;
using Error = DBreeze.Exceptions.DBreezeException.eDBreezeExceptions;

internal static class NestedWriteKeyTests
{
    private const string Entries = "entries";
    private const string Side = "side";
    private const string Parent = "parent";
    private const string NullValue = "nil-value";
    private static readonly DbUTF8 MaxKey = new(new string('\u00E9', 32767) + "a");
    private static readonly DbUTF8 TooLong = new(new string('\u00E9', 32768));

    private sealed class Loopback(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] request) => handler.ParseProtocol(request);
    }

    internal static void Run(string testRoot)
    {
        foreach (var storage in Enum.GetValues<Mode>())
        {
            string path = Directory.CreateDirectory(Path.Combine(testRoot, $"nested-write-key-{storage}-{Guid.NewGuid():N}")).FullName;
            bool remote = storage == Mode.RemoteInstance;
            string serverPath = Path.Combine(path, "server");
            string directPath = Directory.CreateDirectory(Path.Combine(path, "direct")).FullName;
            if (remote)
                Directory.CreateDirectory(Path.Combine(serverPath, "direct"));
            using var server = remote ? new RemoteTablesHandler(serverPath) : null;
            using (var config = CreateConfig())
            using (DBreezeEngine engine = Open(config))
            {
                WriteCases(engine);
                Verify(engine);
                Rollback(engine);
                Verify(engine);
                for (ushort width = 1; width <= 8; width++)
                {
                    int number = 10000000 + width;
                    string file = remote ? $"direct/{number}" : Path.Combine(directPath, number.ToString());
                    RawCase(config, file, width);
                }
            }
            if (storage == Mode.MEMORY)
                continue;
            using var reopenConfig = CreateConfig();
            using DBreezeEngine reopened = Open(reopenConfig);
            Verify(reopened);

            DBreezeConfiguration CreateConfig() => new()
            {
                Storage = storage,
                DBreezeDataFolderName = remote ? "db" : path,
                RICommunicator = remote ? new Loopback(server) : null
            };

            DBreezeEngine Open(DBreezeConfiguration config) => remote ? new DBreezeRemoteEngine(config) : new DBreezeEngine(config);
        }
    }

    private static void WriteCases(DBreezeEngine engine)
    {
        using (var seed = Begin(engine))
        {
            seed.Insert(Entries, "x", 3);
            seed.Insert<string, byte[]>(Entries, NullValue, null);
            using var child = seed.InsertTable(Entries, Parent, 0);
            child.Insert(1, 111);
            child.Insert(3, 333);
            using var sibling = seed.InsertTable(Entries, Parent, 1);
            sibling.Insert(1, 444);
            seed.Commit();
        }

        using var tx = Begin(engine);
        tx.SynchronizeTables(Entries, Side, "boundary");
        var existingNull = tx.Select<string, byte[]>(Entries, NullValue);
        Require(existingNull.Exists && existingNull.Value == null, "The existing parent must have a null value.");
        CheckMissing(() => tx.SelectTable(Entries, NullValue, 0), "Null-valued parent before opening for write");
        tx.Insert(Entries, "x", 5);
        tx.Insert(Side, 1, 17);
        using var outer = tx.InsertTable(Entries, Parent, 0);
        using var adjacent = tx.InsertTable(Entries, Parent, 1);
        outer.Insert(1, 112);
        outer.Insert(2, 222);
        adjacent.Insert(1, 445);

        CheckNull<string>(null);
        CheckNull<byte[]>(null);
        CheckNull<int?>(null);
        CheckNull(new DbAscii((string)null));
        CheckNull(new DbUTF8((string)null));
        CheckNull(new DbUnicode((string)null));

        Require(MaxKey.GetBytes().Length == UInt16.MaxValue && TooLong.GetBytes().Length == UInt16.MaxValue + 1,
            "The inputs must have the intended encoded lengths.");
        using var boundary = tx.InsertTable("boundary", MaxKey, 0);
        boundary.Insert(1, 650);
        Reject(() => tx.InsertTable("never-long", TooLong, 0), Error.KEY_IS_TOO_LONG, "Missing table and oversized converted key");
        Reject(() => tx.InsertTable("boundary", TooLong, 0), Error.KEY_IS_TOO_LONG, "Existing table and oversized converted key");
        Reject(() => outer.GetTable(TooLong, 0), Error.KEY_IS_TOO_LONG, "Nested writer and oversized converted key");
        Require(tx.Select<string, int>(Entries, "x").Value == 5 && tx.Select<int, int>(Side, 1).Value == 17,
            "A rejected key lost unrelated draft values.");
        CheckRows(outer, (1, 112), (2, 222), (3, 333));
        CheckRows(adjacent, (1, 445));

        using var emptyString = tx.InsertTable(Entries, String.Empty, 0);
        emptyString.Insert(1, 60);
        using var emptyBytes = tx.InsertTable(Entries, Array.Empty<byte>(), 1);
        emptyBytes.Insert(1, 61);
        using var formerlyNull = tx.InsertTable(Entries, NullValue, 0);
        formerlyNull.Insert(1, 70);
        using var emptyChild = outer.GetTable(String.Empty, 0);
        emptyChild.Insert(1, 80);
        using var emptyChildBytes = outer.GetTable(Array.Empty<byte>(), 1);
        emptyChildBytes.Insert(1, 81);
        tx.Commit();

        void CheckNull<TKey>(TKey key)
        {
            string kind = typeof(TKey).Name;
            Reject(() => tx.InsertTable("never-null", key, 0), Error.KEY_CANT_BE_NULL, $"Missing table and {kind}");
            Reject(() => tx.InsertTable(Entries, key, 0), Error.KEY_CANT_BE_NULL, $"Existing table and {kind}");
            Reject(() => outer.GetTable(key, 0), Error.KEY_CANT_BE_NULL, $"Nested writer and {kind}");
            CheckMissing(() => tx.SelectTable(Entries, key, 0), $"Root lookup with {kind}");
            using var readonlyChild = tx.SelectTable(Entries, Parent, 0);
            CheckMissing(() => readonlyChild.GetTable(key, 0), $"Nested reader with {kind}");
        }
    }

    private static void Verify(DBreezeEngine engine)
    {
        using var tx = Begin(engine);
        Require(!engine.Scheme.IfUserTableExists("never-null") && !engine.Scheme.IfUserTableExists("never-long"),
            "A rejected insertion registered its table in the schema.");
        Require(tx.Count(Entries) == 4 && tx.Select<string, int>(Entries, "x").Value == 5 && tx.Select<int, int>(Side, 1).Value == 17,
            "The root table lost rows or independent updates.");
        using var child = tx.SelectTable(Entries, Parent, 0);
        using var adjacent = tx.SelectTable(Entries, Parent, 1);
        Require(child.Count() == 4, "Child count must include the newly inserted nested root.");
        Require(child.Select<int, int>(1).Value == 112 && child.Select<int, int>(2).Value == 222 && child.Select<int, int>(3).Value == 333,
            "Nested point reads lost a committed update.");
        byte[][] keys = [[], [0x80, 0, 0, 1], [0x80, 0, 0, 2], [0x80, 0, 0, 3]];
        var expected = keys.Select(Convert.ToHexString).ToArray();
        Require(child.SelectForward<byte[], byte[]>().Select(row => Convert.ToHexString(row.Key)).SequenceEqual(expected), "Unexpected encoded forward keys.");
        Require(child.SelectBackward<byte[], byte[]>().Select(row => Convert.ToHexString(row.Key)).SequenceEqual(expected.Reverse()), "Unexpected encoded backward keys.");
        CheckRows(adjacent, (1, 445));
        CheckMissing(() => tx.SelectTable<string>(Entries, null, 0), "New transaction root reader with null key");
        CheckMissing(() => child.GetTable(new DbUTF8((string)null), 0), "New nested reader with converted null key");
        ReadOne(() => tx.SelectTable(Entries, String.Empty, 0), 60);
        ReadOne(() => tx.SelectTable(Entries, Array.Empty<byte>(), 1), 61);
        ReadOne(() => tx.SelectTable(Entries, NullValue, 0), 70);
        ReadOne(() => child.GetTable(String.Empty, 0), 80);
        ReadOne(() => child.GetTable(Array.Empty<byte>(), 1), 81);
        ReadOne(() => tx.SelectTable("boundary", MaxKey.GetBytes(), 0), 650);
        var key = tx.SelectForward<byte[], byte[]>("boundary").Single().Key;
        Require(tx.Count("boundary") == 1 && key.AsSpan().SequenceEqual(MaxKey.GetBytes()), "The 65,535-byte parent key changed.");
    }

    private static void Rollback(DBreezeEngine engine)
    {
        using var tx = Begin(engine);
        tx.SynchronizeTables(Entries, Side);
        tx.Insert(Entries, "x", 99);
        tx.Insert(Side, 1, 100);
        using var child = tx.InsertTable(Entries, Parent, 0);
        child.Insert(4, 444);
        Reject(() => tx.InsertTable<string>(Entries, null, 0), Error.KEY_CANT_BE_NULL, "Root rejection before explicit rollback");
        Reject(() => child.GetTable(new DbUTF8((string)null), 0), Error.KEY_CANT_BE_NULL, "Nested rejection before explicit rollback");
        Require(child.Count() == 5 && child.Select<int, int>(4).Value == 444, "Rejection prematurely rolled back a draft.");
        tx.Rollback();
    }

    private static void RawCase(DBreezeConfiguration config, string file, ushort width)
    {
        using var tree = new LTrie(new StorageLayer(file, new TrieSettings { POINTER_LENGTH = width }, config));
        byte[] marker = [2];
        tree.Add(marker, [10]);
        tree.Commit();
        tree.Add(marker, [20]);
        var existing = tree.GetKey(marker, false, true);
        byte[] missing = null;
        Reject(() => tree.GetTable(existing, ref missing, 0, tree, true, false), Error.KEY_CANT_BE_NULL, $"Direct writer at width {width}");
        CheckMissing(() => tree.GetTable(existing, ref missing, 0, tree, false, false), $"Direct reader at width {width}");
        if (width == 5)
        {
            byte[] oversized = TooLong.GetBytes();
            Reject(() => tree.GetTable(existing, ref oversized, 0, tree, true, false), Error.KEY_IS_TOO_LONG, "Direct writer and oversized key");
        }
        Require(tree.GetKey(marker, false, true).GetFullValue(false).AsSpan().SequenceEqual(new byte[] { 20 }),
            "Direct rejection discarded an unrelated draft row.");
        byte[] empty = [];
        using (var child = tree.GetTable(tree.GetKey(empty, false, true), ref empty, 0, tree, true, false))
        {
            child.Insert(1, 1);
            tree.Commit();
        }
        ReadOne(() => tree.GetTable(tree.GetKey(empty, true, true), ref empty, 0, tree, false, true), 1);
        Require(tree.Count(true) == 2 && tree.GetKey(marker, true, true).GetFullValue(true).AsSpan().SequenceEqual(new byte[] { 20 }),
            $"Incorrect direct commit at width {width}.");
    }

    private static Transaction Begin(DBreezeEngine engine) =>
        engine is DBreezeRemoteEngine remote ? remote.GetTransaction() : engine.GetTransaction();

    private static void Reject(Func<NestedTable> operation, Error code, string context)
    {
        try { using var child = operation(); }
        catch (DBreezeException ex) when (ex.Message == DBreezeException.Throw(code).Message) { return; }
        throw new InvalidOperationException($"{context} did not reject {code}.");
    }

    private static void CheckMissing(Func<NestedTable> operation, string context)
    {
        using var child = operation();
        Require(child.Count() == 0 && !child.Select<int, int>(1).Exists && !child.SelectForward<int, int>().Any(),
            $"{context} returned an existing child.");
    }

    private static void ReadOne(Func<NestedTable> open, int value)
    {
        using var child = open();
        CheckRows(child, (1, value));
    }

    private static void CheckRows(NestedTable child, params (int Key, int Value)[] rows)
    {
        Require(child.Count() == (ulong)rows.Length, "Unexpected nested count.");
        foreach (var (key, value) in rows)
        {
            var actual = child.Select<int, int>(key);
            Require(actual.Exists && actual.Value == value, $"Unexpected value for nested key {key}.");
        }
        Require(child.SelectForward<int, int>().Select(row => (row.Key, row.Value)).SequenceEqual(rows), "Unexpected forward nested rows.");
        Require(child.SelectBackward<int, int>().Select(row => (row.Key, row.Value)).SequenceEqual(rows.Reverse()), "Unexpected backward nested rows.");
    }

    private static void Require(bool expected, string message)
    {
        if (!expected)
            throw new InvalidOperationException(message);
    }
}
