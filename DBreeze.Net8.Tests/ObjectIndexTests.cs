using DBreeze;
using DBreeze.DataTypes;
using DBreeze.Exceptions;
using DBreeze.Storage.RemoteInstance;
using DBreeze.Transactions;
using Index = DBreeze.Objects.DBreezeIndex;
using Item = DBreeze.Objects.DBreezeObject<byte[]>;
using Mode = DBreeze.DBreezeConfiguration.eStorage;

internal static class ObjectIndexTests
{
    private sealed class Loopback(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] request) => handler.ParseProtocol(request);
    }

    private static Item Record(byte value, byte secondary, byte id = 1, int size = 1) => new()
    {
        Entity = Enumerable.Repeat(value, size).ToArray(),
        IncludeOldEntityIntoResult = true,
        Indexes = [new(2, secondary), new(1, id) { PrimaryIndex = true }, new(3, id) { AddPrimaryToTheEnd = false }]
    };

    internal static void Run(string root)
    {
        Throws<Exception>(() => new Index(0, 7), "zero");
        foreach (var storage in new[] { Mode.MEMORY, Mode.DISK, Mode.RemoteInstance })
        {
            string path = Directory.CreateDirectory(Path.Combine(root, "object-" + Guid.NewGuid().ToString("N"))).FullName;
            bool remote = storage == Mode.RemoteInstance;
            using var server = remote ? new RemoteTablesHandler(Path.Combine(path, "server")) : null;
            using var config = new DBreezeConfiguration
            {
                Storage = storage, DBreezeDataFolderName = remote ? "db" : path,
                RICommunicator = remote ? new Loopback(server) : null
            };
            using DBreezeEngine db = remote ? new DBreezeRemoteEngine(config) : new DBreezeEngine(config);
            Inputs(db);
            Ownership(db);
            Snapshots(db);
            foreach (bool fast in new[] { false, true })
            foreach (bool flush in new[] { false, true })
                Changes(db, fast, flush);
        }
    }

    private static void Inputs(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        const string t = "inputs";
        var item = Record(7, 8);
        item.Indexes.Add(new Index(2, 9));
        Throws<Exception>(() => tx.ObjectInsert(t, item), "duplicated");
        item.Indexes.RemoveAt(3);
        byte[] address = tx.ObjectInsert(t, item).PtrToObject;
        Array.Clear(address);
        foreach (bool fresh in new[] { false, true })
        {
            var empty = new Item { Entity = [9], NewEntity = fresh, Indexes = [new(1, (object)null) { PrimaryIndex = true }] };
            Throws<DBreezeException>(() => tx.ObjectInsert(t, empty));
            var large = Record(9, 2);
            large.Indexes.Add(new Index(4, new byte[65534]));
            Throws<DBreezeException>(() => tx.ObjectInsert(t, large));
        }
        tx.Commit();
        Verify(tx, t, 7, 8);
        item.Entity = [9];
        tx.ObjectInsert(t, item);
        tx.Commit();
        Verify(tx, t, 9, 8);
        var same = tx.ObjectInsert(t, item);
        Check(!same.EntityWasInserted && same.OldEntityWasFound && same.PtrToObject == null);
        var unique = new Item { Entity = [1], NewEntity = true, Indexes = [new(4, (byte)3) { AddPrimaryToTheEnd = false }] };
        tx.ObjectInsert(t, unique);
        tx.ObjectInsert(t, new Item { Entity = [2], Indexes = [new(5, Array.Empty<byte>()) { PrimaryIndex = true }] });
        tx.Commit();
        Check(Read(tx, t, [4, 3]) == 1 && Read(tx, t, [5]) == 2);
    }

    private static void Changes(DBreezeEngine db, bool fast, bool flush)
    {
        string t = $"changes-{fast}-{flush}";
        using var tx = db.GetTransaction();
        var original = tx.ObjectInsert(t, Record(1, 10, size: 3)).PtrToObject;
        tx.Commit();
        foreach (int length in new[] { 1, 3, 193 })
        {
            foreach (byte[] key in new byte[][] { [1, 1], [2, 20, 1], [3, 1] })
            {
                tx.ObjectInsert(t, Record(2, 20, size: length), fast);
                if (flush) tx.RandomKeySorter.Flush(t);
                tx.ObjectRemove(t, key, fast);
                tx.RandomKeySorter.Flush(t);
                Check(tx.Count(t) == 0);
                tx.Rollback();
                Verify(tx, t, 1, 10);
            }
            byte[] updated = tx.ObjectInsert(t, Record(2, 20, size: length), fast).PtrToObject;
            if (flush) tx.RandomKeySorter.Flush(t);
            var second = tx.ObjectInsert(t, Record(1, 10, size: 3));
            Check(second.OldEntityWasFound && second.OldEntity.SequenceEqual(Enumerable.Repeat((byte)2, length)));
            Check(second.EntityWasInserted && second.PtrToObject.SequenceEqual(updated));
            tx.Commit();
            Verify(tx, t, 1, 10);
        }

        tx.ObjectInsert(t, Record(3, 30), fast);
        tx.ObjectRemove(t, [2, 10, 1]);
        tx.Commit();
        Verify(tx, t, 3, 30);
        tx.ObjectRemove(t, [1, 1]);
        var replacement = tx.ObjectInsert(t, Record(4, 40), fast);
        Check(!replacement.OldEntityWasFound);
        tx.Commit();
        Verify(tx, t, 4, 40);
        tx.ObjectInsert(t, Record(5, 50), fast);
        if (flush) tx.RandomKeySorter.Flush();
        tx.ObjectRemove(t, [1, 1], fast);
        tx.Commit();
        Check(tx.Count(t) == 0);
        if (fast) Check(tx.ObjectGetByFixedAddress<byte[]>(t, original).Entity[0] == 1);
    }

    private static void Ownership(DBreezeEngine db)
    {
        foreach (bool flush in new[] { false, true })
        {
            using var tx = db.GetTransaction();
            string t = "shared-" + flush;
            var left = Record(1, 11);
            var right = Record(2, 12, 2);
            left.Indexes[2] = new Index(3, (byte)2) { AddPrimaryToTheEnd = false };
            tx.ObjectInsert(t, left);
            tx.ObjectInsert(t, right);
            if (flush) tx.Commit();
            tx.ObjectRemove(t, [1, 1]);
            tx.Commit();
            Check(tx.Count(t) == 3 && Read(tx, t, [3, 2]) == 2);
        }
    }

    private static void Snapshots(DBreezeEngine db)
    {
        const string t = "snapshots";
        using var tx = db.GetTransaction();
        tx.ObjectInsert(t, Record(1, 10));
        tx.Commit();
        var snapshot = tx.Select<byte[], byte[]>(t, [1, 1]).ObjectGet<byte[]>();
        tx.ObjectInsert(t, Record(2, 20));
        tx.Commit();
        snapshot.Entity = [3];
        snapshot.Indexes = Record(3, 30).Indexes;
        snapshot.IncludeOldEntityIntoResult = true;
        var updated = tx.ObjectInsert(t, snapshot);
        Check(updated.OldEntity.SequenceEqual(new byte[] { 2 }));
        tx.Commit();
        Verify(tx, t, 3, 30);
        tx.ObjectInsert(t, Record(4, 40), true);
        Throws<InvalidOperationException>(() => tx.ObjectInsert(t, snapshot));
        tx.Commit();
        Verify(tx, t, 4, 40);
        var partial = Record(5, 50);
        partial.Indexes.RemoveAt(2);
        partial.Indexes[0] = new Index(2, (object)null);
        tx.ObjectInsert(t, partial, true);
        tx.Commit();
        Check(tx.Count(t) == 2 && Read(tx, t, [3, 1]) == 5 && Read(tx, t, [1, 1]) == 5);
    }

    private static byte Read(Transaction tx, string table, byte[] key) =>
        tx.Select<byte[], byte[]>(table, key).ObjectGet<byte[]>().Entity[0];

    private static void Verify(Transaction tx, string t, byte value, byte secondary)
    {
        Check(tx.Count(t) == 3);
        foreach (byte[] key in new byte[][] { [1, 1], [2, secondary, 1], [3, 1] })
            Check(Read(tx, t, key) == value);
    }

    private static void Throws<T>(Action action, string message = null) where T : Exception
    {
        try { action(); }
        catch (T ex) when (message == null || ex.Message.Contains(message)) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    private static void Check(bool success, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!success) throw new Exception("Object index check failed at line " + line);
    }
}
