using DBreeze;
using DBreeze.Exceptions;
using DBreeze.Storage.RemoteInstance;
using Mode = DBreeze.DBreezeConfiguration.eStorage;

internal static class PartialOverwriteTests
{
    private sealed class Loopback(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] request) => handler.ParseProtocol(request);
    }

    private static readonly byte[] Initial = [10, 20, 30, 40];
    private static readonly byte[] Patched = [10, 83, 30, 40];
    private static readonly byte[] Extended = [10, 20, 30, 40, 0, 0, 0, 0, 0, 90];

    internal static void Run(string testRoot)
    {
        foreach (var storage in Enum.GetValues<Mode>())
        {
            string path = Directory.CreateDirectory(Path.Combine(testRoot, "overwrite-" + Guid.NewGuid().ToString("N"))).FullName;
            bool remote = storage == Mode.RemoteInstance;
            using var server = remote ? new RemoteTablesHandler(Path.Combine(path, "server")) : null;
            using var config = new DBreezeConfiguration
            {
                Storage = storage,
                DBreezeDataFolderName = remote ? "db" : path,
                RICommunicator = remote ? new Loopback(server) : null
            };
            using DBreezeEngine db = remote ? new DBreezeRemoteEngine(config) : new DBreezeEngine(config);
            TopLevel(db);
            Nested(db);
            ParentSlotMigration(db);
            EmptyValues(db);
        }
    }

    private static void TopLevel(DBreezeEngine db)
    {
        const string table = "main";
        byte[] published;
        using (var tx = db.GetTransaction())
        {
            tx.SynchronizeTables(table, "marker", "unchanged");
            tx.Insert(table, 1, Initial, out var first);
            tx.Insert(table, 2, new byte[24], out var second);
            tx.Insert("unchanged", 1, Initial, out var unchanged);
            tx.Commit();

            tx.Insert(table, 2, Initial, out var reserved);
            RequireAddress(second, reserved, true);
            tx.Commit();

            tx.Technical_SetTable_OverwriteIsNotAllowed(table);
            tx.Technical_SetTable_OverwriteIsNotAllowed(table);
            var block = tx.InsertDataBlockWithFixedAddress(table, null, Initial);
            RequireAddress(block, tx.InsertDataBlockWithFixedAddress(table, block, Patched), true);
            tx.InsertPart(table, 1, new byte[] { 83 }, 1, out published, out bool updated);
            if (!updated)
                throw new Exception("InsertPart reported an existing row as new.");
            RequireAddress(first, published, false);
            tx.InsertPart(table, 2, new byte[] { 90 }, 9, out var extended);
            RequireAddress(second, extended, false);
            tx.InsertPart("unchanged", 1, new byte[] { 83 }, 1, out var ordinary);
            RequireAddress(unchanged, ordinary, true);
            tx.Insert("marker", 1, 21);
            tx.Commit();

            RequireValue(tx.SelectDataBlockWithFixedAddress<byte[]>(table, block), Patched);
            RequireValue(tx.Select<int, byte[]>(table, 1).Value, Patched);
            RequireValue(tx.Select<int, byte[]>(table, 2).Value, Extended);
            RequireValue(tx.SelectDirect<int, byte[]>(table, first).Value, Initial);
            RequireValue(tx.SelectDirect<int, byte[]>(table, second).Value, Initial);
            RequireValue(tx.SelectDirect<int, byte[]>(table, extended).Value, Extended);

            tx.InsertPart(table, 1, new byte[] { 99 }, 2, out var rolledBack);
            RequireAddress(published, rolledBack, false);
            tx.Rollback();
            RequireValue(tx.Select<int, byte[]>(table, 1).Value, Patched);
            tx.Insert(table, 1, Initial, out var full);
            RequireAddress(published, full, false);
        }

        // Even an unused request must stop affecting the next writer.
        using (var tx = db.GetTransaction())
            tx.Technical_SetTable_OverwriteIsNotAllowed(table);

        using (var tx = db.GetTransaction())
        {
            RequireAddress(published, tx.Select<int, byte[]>(table, 1).LinkToValue, true);
            tx.InsertPart(table, 1, new byte[] { 20 }, 1, out var ordinary);
            RequireAddress(published, ordinary, true);
            tx.Commit();
            RequireValue(tx.SelectDirect<int, byte[]>(table, ordinary).Value, Initial);
        }
    }

    private static void Nested(DBreezeEngine db)
    {
        const string table = "nested";
        using var tx = db.GetTransaction();
        using var child = tx.InsertTable(table, 11, 0);
        using var sibling = tx.InsertTable(table, 11, 2);
        child.Insert(1, Initial, out var first);
        sibling.Insert(1, Initial, out var neighbor);
        tx.Commit();

        child.Technical_SetTable_OverwriteIsNotAllowed();
        child.InsertPart(1, new byte[] { 83 }, 1, out var published);
        sibling.InsertPart(1, new byte[] { 83 }, 1, out var ordinary);
        RequireAddress(first, published, false);
        RequireAddress(neighbor, ordinary, true);
        tx.Commit();

        RequireValue(child.SelectDirect<int, byte[]>(first).Value, Initial);
        RequireValue(child.SelectDirect<int, byte[]>(published).Value, Patched);
        child.InsertPart(1, new byte[] { 90 }, 3, out var rolledBack);
        RequireAddress(published, rolledBack, false);
        tx.Rollback();
        child.Insert(1, Initial, out var full);
        RequireAddress(published, full, false);
        tx.Rollback();

        // Keep a handle alive so the next writer reuses the same child tree.
        tx.Dispose();
        using var next = db.GetTransaction();
        using var read = next.SelectTable(table, 11, 0);
        try
        {
            read.Technical_SetTable_OverwriteIsNotAllowed();
            throw new Exception("A read handle changed the write policy.");
        }
        catch (DBreezeException)
        {
        }

        using var reopened = next.InsertTable(table, 11, 0);
        reopened.InsertPart(1, new byte[] { 20 }, 1, out ordinary);
        RequireAddress(published, ordinary, true);
        next.Commit();
        RequireValue(reopened.Select<int, byte[]>(1).Value, Initial);
    }

    private static void ParentSlotMigration(DBreezeEngine db)
    {
        const string table = "parent";
        using var tx = db.GetTransaction();
        using var child = tx.InsertTable(table, 11, 0);
        child.Insert(1, Patched);
        tx.Commit();
        var original = tx.Select<int, byte[]>(table, 11).LinkToValue;
        tx.Technical_SetTable_OverwriteIsNotAllowed(table);
        using (var temporary = tx.InsertTable(table, 11, 2))
        {
            temporary.Insert(1, Extended);
            RequireAddress(original, tx.Select<int, byte[]>(table, 11).LinkToValue, false);
            tx.Rollback();
        }
        RequireAddress(original, tx.Select<int, byte[]>(table, 11).LinkToValue, true);
        child.Insert(2, Initial);
        using var grown = tx.InsertTable(table, 11, 2);
        grown.Insert(3, Extended);
        tx.Commit();
        RequireValue(child.Select<int, byte[]>(1).Value, Patched);
        RequireValue(child.Select<int, byte[]>(2).Value, Initial);
        RequireValue(grown.Select<int, byte[]>(3).Value, Extended);
    }

    private static void EmptyValues(DBreezeEngine db)
    {
        byte[] key = new byte[105];
        foreach (bool reserved in new[] { false, true })
        foreach (bool wasNull in new[] { false, true })
        {
            string table = $"empty-{reserved}-{wasNull}";
            using var tx = db.GetTransaction();
            if (reserved)
            {
                tx.Insert(table, key, new byte[24]);
                tx.Commit();
            }

            byte[] empty = wasNull ? null : Array.Empty<byte>();
            tx.Insert(table, key, empty, out var previous);
            tx.Commit();

            tx.InsertPart(table, key, Array.Empty<byte>(), 0, out var same);
            RequireAddress(previous, same, true);
            tx.Rollback();

            tx.Technical_SetTable_OverwriteIsNotAllowed(table);
            tx.InsertPart(table, key, new byte[] { 83 }, 1, out var moved);
            RequireAddress(previous, moved, false);
            tx.Commit();
            byte[] oldValue = tx.SelectDirect<byte[], byte[]>(table, previous).Value;
            if (wasNull ? oldValue != null : oldValue == null || oldValue.Length != 0)
                throw new Exception("Partial update changed the prior empty value.");
            RequireValue(tx.Select<byte[], byte[]>(table, key).Value, [0, 83]);
        }
    }

    private static void RequireAddress(byte[] previous, byte[] current, bool same)
    {
        if (previous.AsSpan().SequenceEqual(current) != same)
            throw new Exception($"Unexpected value address. Previous {Convert.ToHexString(previous)}, current {Convert.ToHexString(current)}, expected same {same}.");
    }

    private static void RequireValue(byte[] actual, byte[] expected)
    {
        if (!actual.AsSpan().SequenceEqual(expected))
            throw new Exception($"Unexpected value. Expected {Convert.ToHexString(expected)}, actual {(actual == null ? "null" : Convert.ToHexString(actual))}.");
    }
}
