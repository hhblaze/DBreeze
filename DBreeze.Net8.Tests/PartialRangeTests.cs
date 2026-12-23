using DBreeze;
using DBreeze.Storage.RemoteInstance;
using Mode = DBreeze.DBreezeConfiguration.eStorage;

internal static class PartialRangeTests
{
    private sealed class Loopback(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] request) => handler.ParseProtocol(request);
    }

    private static void Check(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!ok) throw new Exception($"Partial range assertion failed at line {line}");
    }

    internal static void Run(string root)
    {
        foreach (var mode in Enum.GetValues<Mode>())
        {
            string path = Directory.CreateDirectory(Path.Combine(root, "ranges-" + Guid.NewGuid().ToString("N"))).FullName;
            bool remote = mode == Mode.RemoteInstance;
            using var server = remote ? new RemoteTablesHandler(Path.Combine(path, "server")) : null;
            using var config = new DBreezeConfiguration
            {
                Storage = mode,
                DBreezeDataFolderName = remote ? "db" : path,
                RICommunicator = remote ? new Loopback(server) : null
            };
            using DBreezeEngine db = remote ? new DBreezeRemoteEngine(config) : new DBreezeEngine(config);
            Ranges(db);
            Sizes(db);
            Collections(db);
        }
    }

    private static void Ranges(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        tx.SynchronizeTables("normal", "parent");
        var child = tx.InsertTable("parent", 1, 0);
        byte[] initial = new byte[65541];
        new Random(73).NextBytes(initial);
        tx.Insert("normal", 1, initial, out var first);
        child.InsertPart(1, initial, 0, out var nested, out bool created);
        Check(!created);
        tx.Commit();

        byte[] expected = initial.ToArray();
        foreach (var (position, count) in new[] { (0, 1), (4094, 9), (4096, 5), (4093, 5), (65535, 6), (0, 0) })
        {
            var patch = Enumerable.Repeat((byte)(position + 77), count).ToArray();
            patch.CopyTo(expected, position);
            tx.InsertPart("normal", 1, patch, (uint)position, out var address, out bool updated);
            child.InsertPart(1, patch, (uint)position, out var nestedAddress, out bool nestedUpdated);
            Check(updated && nestedUpdated && first.SequenceEqual(address) && nested.SequenceEqual(nestedAddress));
            Array.Fill(patch, (byte)0xFF);
        }
        Check(tx.SelectDirect<int, byte[]>("normal", first).Value.SequenceEqual(expected));
        Check(child.SelectDirect<int, byte[]>(nested).Value.SequenceEqual(expected));
        Check(tx.Select<int, byte[]>("normal", 1, true).Value.SequenceEqual(initial));
        Check(child.Select<int, byte[]>(1, true).Value.SequenceEqual(initial));
        tx.Commit();

        // Force pending ranges to reach the rollback journal before rollback.
        for (int i = 0; i < 520; i++)
        {
            tx.InsertPart("normal", 1, new byte[] { 9 }, (uint)(i * 3));
            child.InsertPart(1, new byte[] { 8 }, (uint)(i * 3));
        }
        Check(tx.Select<int, byte[]>("normal", 1, true).Value.SequenceEqual(expected));
        Check(child.Select<int, byte[]>(1, true).Value.SequenceEqual(expected));
        tx.Rollback();
        Check(tx.Select<int, byte[]>("normal", 1).Value.SequenceEqual(expected));
        Check(child.Select<int, byte[]>(1).Value.SequenceEqual(expected));

        // A whole buffered record and a subrange can overlap in either order.
        tx.Insert("normal", 1, initial);
        tx.InsertPart("normal", 1, new byte[] { 17 }, 11);
        initial[11] = 17;
        Check(tx.Select<int, byte[]>("normal", 1).Value.SequenceEqual(initial));
        child.InsertPart(1, new byte[] { 0 }, 3);
        child.Insert(1, initial);
        tx.Commit();
        Check(child.Select<int, byte[]>(1).Value.SequenceEqual(initial));
        Check(tx.Select<int, byte[]>("normal", 1).Value.SequenceEqual(initial));
    }

    private static void Sizes(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        tx.Insert<int, byte[]>("sizes", 1, null);
        tx.InsertPart("sizes", 1, Array.Empty<byte>(), 0);
        Check(tx.Select<int, byte[]>("sizes", 1).Value is { Length: 0 });
        tx.InsertPart("sizes", 2, new byte[] { 7 }, 2, out _, out bool updated);
        Check(!updated);
        tx.InsertPart("sizes", 2, new byte[] { 6, 5 }, 2, out var grown);
        Check(tx.Select<int, byte[]>("sizes", 2).Value.SequenceEqual(new byte[] { 0, 0, 6, 5 }));
        tx.Commit();
        tx.Insert("sizes", 2, new byte[] { 1 });
        tx.InsertPart("sizes", 2, new byte[] { 2 }, 3, out var reused);
        Check(grown.SequenceEqual(reused));
        Check(tx.Select<int, byte[]>("sizes", 2).Value.SequenceEqual(new byte[] { 1, 0, 0, 2 }));
        tx.InsertPart("sizes", 2, new byte[] { 3, 4 }, 1, out var patched);
        Check(grown.SequenceEqual(patched));
        tx.Commit();
        Check(tx.SelectDirect<int, byte[]>("sizes", grown).Value.SequenceEqual(new byte[] { 1, 3, 4, 2 }));
        tx.InsertPart("sizes", 2, Array.Empty<byte>(), 6, out var moved);
        Check(!grown.SequenceEqual(moved));
        Check(tx.Select<int, byte[]>("sizes", 2).Value.SequenceEqual(new byte[] { 1, 3, 4, 2, 0, 0 }));
        tx.Rollback();
        Check(tx.Select<int, byte[]>("sizes", 2).Value.SequenceEqual(new byte[] { 1, 3, 4, 2 }));
    }

    private static void Collections(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        var table = tx.InsertTable("collections", 1, 0);
        var set = tx.InsertTable("collections", 1, 1);
        table.InsertDictionary(new Dictionary<string, int> { ["a"] = 1, ["A"] = 2, ["other"] = 3 }, true);
        set.InsertHashSet(new HashSet<string> { "a", "A", "other" }, true);
        tx.Commit();
        table.InsertDictionary(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["a"] = 9 }, true);
        set.InsertHashSet(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "a" }, true);
        Check(table.SelectDictionary<string, int>().Single().Equals(KeyValuePair.Create("a", 9)));
        Check(set.SelectHashSet<string>().SetEquals(new[] { "a" }));
        tx.Rollback();
        Check(table.SelectDictionary<string, int>().Count == 3 && set.SelectHashSet<string>().Count == 3);

        var parent = tx.InsertTable("collections", 2, 0);
        var numbers = Enumerable.Range(0, 512).ToHashSet();
        parent.InsertHashSet(9, numbers, 0, true);
        parent.InsertDictionary(9, numbers.ToDictionary(k => k), 1, true);
        tx.Commit();
        var next = Enumerable.Range(256, 512).ToHashSet();
        parent.InsertDictionary(9, next.ToDictionary(k => k, k => k + 1), 1, true);
        parent.InsertHashSet(9, next, 0, true);
        tx.Commit();
        Check(parent.SelectHashSet<int, int>(9, 0).SetEquals(next));
        var entries = parent.SelectDictionary<int, int, int>(9, 1);
        Check(entries.Count == 512 && next.All(k => entries[k] == k + 1));
    }
}
