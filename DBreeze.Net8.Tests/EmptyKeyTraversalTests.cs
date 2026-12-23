using DBreeze;
using DBreeze.DataTypes;
using DBreeze.LianaTrie;
using DBreeze.Storage;
using DBreeze.Storage.RemoteInstance;
using DBreeze.Transactions;
using Mode = DBreeze.DBreezeConfiguration.eStorage;

internal static class EmptyKeyTraversalTests
{
    private static readonly byte[] Empty = Array.Empty<byte>();
    private static readonly (byte[] Key, byte[] Value)[] Ordinary =
        [([1], [10]), ([1, 1], [11]), ([2], [20]), ([0xFF], [30])];

    private sealed class Loopback(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] request) => handler.ParseProtocol(request);
    }

    internal static void Run(string testRoot)
    {
        foreach (var storage in Enum.GetValues<Mode>())
        {
            string path = Directory.CreateDirectory(Path.Combine(testRoot, $"empty-key-{storage}-{Guid.NewGuid():N}")).FullName;
            bool remote = storage == Mode.RemoteInstance;
            string serverPath = Path.Combine(path, "server");
            if (remote)
                Directory.CreateDirectory(Path.Combine(serverPath, "raw"));
            using var server = remote ? new RemoteTablesHandler(serverPath) : null;
            using var config = new DBreezeConfiguration
            {
                Storage = storage,
                DBreezeDataFolderName = remote ? "db" : Path.Combine(path, "db"),
                RICommunicator = remote ? new Loopback(server) : null
            };
            using DBreezeEngine engine = remote ? new DBreezeRemoteEngine(config) : new DBreezeEngine(config);
            PublicTables(engine, storage.ToString());
            ReplaceSet(engine, false, storage.ToString());
            ReplaceSet(engine, true, storage.ToString());
            for (int protocol = 0; protocol <= 1; protocol++)
            for (int kind = 0; kind <= 1; kind++)
            {
                int number = 10000001 + protocol * 2 + kind;
                string file = remote ? $"raw/{number}" : Path.Combine(path, number.ToString());
                RawTail(config, file, protocol, kind == 0 ? null : Empty, $"{storage}/tail/{protocol}/{kind}");
            }
        }
    }

    private static void ReplaceSet(DBreezeEngine engine, bool nested, string context)
    {
        string table = nested ? "nested-set" : "set";

        void Replace(HashSet<string> keys, bool rollback = false)
        {
            using var tx = Begin(engine);
            tx.ValuesLazyLoadingIsOn = true;
            if (nested)
                tx.InsertHashSet(table, 1, keys, 0, true);
            else
                tx.InsertHashSet(table, keys, true);
            if (rollback)
                tx.Rollback();
            else
                tx.Commit();
        }

        void Check(params string[] expected)
        {
            foreach (bool lazy in new[] { true, false })
            {
                using var tx = Begin(engine);
                tx.ValuesLazyLoadingIsOn = lazy;
                using var child = nested ? tx.SelectTable(table, 1, 0) : null;
                var actual = nested ? child.SelectHashSet<string>() : tx.SelectHashSet<string>(table);
                var count = nested ? child.Count() : tx.Count(table);
                Require(count == (ulong)expected.Length,
                    $"{context}/{table}/lazy={lazy}: expected {expected.Length} rows, got {count}.");
                Require(!actual.Contains(null) && actual.SetEquals(expected),
                    $"{context}/{table}/lazy={lazy}: wrong set members, null key present = {actual.Contains(null)}.");
                var empty = nested ? child.Select<string, byte[]>("") : tx.Select<string, byte[]>(table, "");
                Require(empty.Exists == expected.Contains("") && (!empty.Exists || empty.Value == null),
                    $"{context}/{table}/lazy={lazy}: empty key and set membership differ.");
            }
        }

        // Reuse a populated root so the empty key with null value ends at EOF.
        Replace(["a", "A", "ab", "é"]);
        Replace([]);
        Replace(["ab", "é", ""]);
        Check("ab", "é", "");
        Replace([]);
        Check();
        Replace([""]);
        Replace([], rollback: true);
        Check("");
        Replace([]);
        Check();
    }

    private static void PublicTables(DBreezeEngine engine, string context)
    {
        byte[][] payloads = [null, Empty, [0xEE]];
        for (int i = 0; i < payloads.Length; i++)
        {
            byte[] emptyValue = payloads[i];
            string table = "main-" + i;
            string nested = "nested-" + i;
            using (var seed = Begin(engine))
            {
                seed.SynchronizeTables(table, nested);
                using var child = seed.InsertTable(nested, 1, 0);
                foreach (var (key, value) in Ordinary)
                {
                    seed.Insert(table, key, value);
                    child.Insert(key, value);
                }
                seed.Insert(table, Empty, emptyValue);
                child.Insert(Empty, emptyValue);
                seed.Commit();
            }
            foreach (bool lazy in new[] { false, true })
            {
                using var read = Begin(engine);
                read.ValuesLazyLoadingIsOn = lazy;
                using var child = read.SelectTable(nested, 1, 0);
                child.ValuesLazyLoadingIsOn = lazy;
                Require(read.Count(table) == 5 && child.Count() == 5, "Incorrect committed count.");
                Verify($"{context}/{i}/{lazy}/main", emptyValue,
                    key => read.Select<byte[], byte[]>(table, key),
                    link => read.SelectDirect<byte[], byte[]>(table, link),
                    forward => forward ? read.SelectForward<byte[], byte[]>(table) : read.SelectBackward<byte[], byte[]>(table),
                    (forward, include) => forward ? read.SelectForwardStartFrom<byte[], byte[]>(table, Empty, include)
                        : read.SelectBackwardStartFrom<byte[], byte[]>(table, Empty, include),
                    (forward, skip) => forward ? read.SelectForwardSkipFrom<byte[], byte[]>(table, Empty, skip)
                        : read.SelectBackwardSkipFrom<byte[], byte[]>(table, Empty, skip));

                Verify($"{context}/{i}/{lazy}/nested", emptyValue,
                    key => child.Select<byte[], byte[]>(key),
                    link => child.SelectDirect<byte[], byte[]>(link),
                    forward => forward ? child.SelectForward<byte[], byte[]>() : child.SelectBackward<byte[], byte[]>(),
                    (forward, include) => forward ? child.SelectForwardStartFrom<byte[], byte[]>(Empty, include)
                        : child.SelectBackwardStartFrom<byte[], byte[]>(Empty, include),
                    (forward, skip) => forward ? child.SelectForwardSkipFrom<byte[], byte[]>(Empty, skip)
                        : child.SelectBackwardSkipFrom<byte[], byte[]>(Empty, skip));
            }
        }

        using var transaction = Begin(engine);
        using var nestedChild = transaction.SelectTable("nested-0", 1, 0);
        CheckDeferredNull(transaction.SelectForwardStartFrom<byte[], byte[]>("main-0", null, true));
        CheckDeferredNull(transaction.SelectBackwardStartFrom<byte[], byte[]>("main-0", null, true));
        CheckDeferredNull(transaction.SelectForwardSkipFrom<byte[], byte[]>("main-0", null, 0));
        CheckDeferredNull(transaction.SelectBackwardSkipFrom<byte[], byte[]>("main-0", null, 0));
        CheckDeferredNull(nestedChild.SelectForwardStartFrom<byte[], byte[]>(null, true));
        CheckDeferredNull(nestedChild.SelectBackwardStartFrom<byte[], byte[]>(null, true));
        CheckDeferredNull(nestedChild.SelectForwardSkipFrom<byte[], byte[]>(null, 0));
        CheckDeferredNull(nestedChild.SelectBackwardSkipFrom<byte[], byte[]>(null, 0));
    }

    private static void CheckDeferredNull(IEnumerable<Row<byte[], byte[]>> rows)
    {
        using var iterator = rows.GetEnumerator();
        try
        {
            iterator.MoveNext();
        }
        catch (NullReferenceException)
        {
            return;
        }

        throw new InvalidOperationException("The null boundary must fail on the first move.");
    }

    private static void Verify(string context, byte[] emptyValue,
        Func<byte[], Row<byte[], byte[]>> point, Func<byte[], Row<byte[], byte[]>> direct,
        Func<bool, IEnumerable<Row<byte[], byte[]>>> full,
        Func<bool, bool, IEnumerable<Row<byte[], byte[]>>> start,
        Func<bool, ulong, IEnumerable<Row<byte[], byte[]>>> skip)
    {
        (byte[] Key, byte[] Value)[] expected = [(Empty, emptyValue), .. Ordinary];
        Require(!point(null).Exists, $"{context}: null was treated as the empty key.");
        foreach (var (key, value) in expected)
        {
            var row = point(key);
            Match(row, key, value, context + "/point");
            Match(direct(row.LinkToValue), key, value, context + "/direct");
        }
        MatchRows(full(true), expected, context + "/forward");
        MatchRows(full(false), expected.Reverse(), context + "/backward");
        MatchRows(start(true, true), expected, context + "/forward-inclusive");
        MatchRows(start(true, false), Ordinary, context + "/forward-exclusive");
        MatchRows(start(false, true), [(Empty, emptyValue)], context + "/backward-inclusive");
        MatchRows(start(false, false), [], context + "/backward-exclusive");
        foreach (ulong count in new[] { 0UL, 1UL, 3UL, 4UL, ulong.MaxValue })
        {
            MatchRows(skip(true, count), Ordinary.Skip((int)Math.Min(count, (ulong)Ordinary.Length)), context + $"/forward-skip-{count}");
            MatchRows(skip(false, count), [], context + $"/backward-skip-{count}");
        }
    }

    private static void RawTail(DBreezeConfiguration config, string file, int protocol, byte[] payload, string context)
    {
        var storage = new StorageLayer(file, new TrieSettings(), config);
        using var trie = new LTrie(storage);
        trie.Add([1], [10]);
        trie.Add([2], [20]);
        trie.Commit();
        if (protocol == 1)
        {
            trie.Add(Empty, new byte[4]);
            trie.Commit();
        }
        byte[] pointer = trie.Add(Empty, payload);
        trie.Commit();

        long offset = 0;
        foreach (byte value in pointer)
            offset = (offset << 8) | value;
        int headerSize = protocol == 0 ? 7 : 11;
        byte[] header = storage.Table_Read(true, offset, headerSize);
        Require(header.Length == headerSize && header[0] == protocol && offset + headerSize == storage.Length,
            $"{context}: the empty-key record must have a complete header ending at EOF.");

        foreach (bool cache in new[] { false, true })
        foreach (bool lazy in new[] { false, true })
        {
            Check(trie.GetKey(Empty, cache, lazy), Empty, payload, $"{context}/{cache}/{lazy}/point");
            var forward = trie.IterateForward(cache, lazy).ToArray();
            var backward = trie.IterateBackward(cache, lazy).ToArray();
            Require(forward.Length == 3 && backward.Length == 3, $"{context}: incorrect full traversal count.");
            Check(forward[0], Empty, payload, $"{context}/{cache}/{lazy}/forward");
            Check(forward[1], [1], [10], context + "/following");
            Check(backward[^1], Empty, payload, $"{context}/{cache}/{lazy}/backward");

            void Check(LTrieRow row, byte[] key, byte[] value, string where)
            {
                Require(row.Exists && row.Key != null && row.Key.AsSpan().SequenceEqual(key), $"{where}: incorrect key.");
                Require(SameValue(row.GetFullValue(cache), value), $"{where}: incorrect value.");
            }
        }
    }

    private static Transaction Begin(DBreezeEngine engine) =>
        engine is DBreezeRemoteEngine remote ? remote.GetTransaction() : engine.GetTransaction();

    private static void MatchRows(IEnumerable<Row<byte[], byte[]>> actual, IEnumerable<(byte[] Key, byte[] Value)> expected, string context)
    {
        using var rows = actual.GetEnumerator();
        foreach (var (key, value) in expected)
        {
            Require(rows.MoveNext(), $"{context}: row is missing.");
            Match(rows.Current, key, value, context);
        }
        Require(!rows.MoveNext(), $"{context}: unexpected extra row.");
    }

    private static void Match(Row<byte[], byte[]> row, byte[] key, byte[] value, string context)
    {
        Require(row.Exists && row.Key != null && row.Key.AsSpan().SequenceEqual(key), $"{context}: incorrect key.");
        Require(SameValue(row.Value, value), $"{context}: incorrect value.");
    }

    private static bool SameValue(byte[] actual, byte[] expected) =>
        expected == null ? actual == null : actual != null && actual.AsSpan().SequenceEqual(expected);

    private static void Require(bool expected, string message)
    {
        if (!expected)
            throw new InvalidOperationException(message);
    }
}
