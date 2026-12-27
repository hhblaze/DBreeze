using DBreeze;
using DBreeze.Storage.RemoteInstance;
using DBreeze.Transactions;
using System.Buffers.Binary;
using Mode = DBreeze.DBreezeConfiguration.eStorage;

internal static class WabiDocumentIdTests
{
    private sealed class Loopback(RemoteTablesHandler server) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] request) => server.ParseProtocol(request);
    }

    private static byte[] Id(int index)
    {
        var id = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(id, index);
        return id;
    }

    private static void Check(bool ok, string step)
    {
        if (!ok) throw new InvalidOperationException("WABI document ID: " + step);
    }

    internal static void Run(string root)
    {
        foreach (Mode mode in new[] { Mode.MEMORY, Mode.DISK, Mode.RemoteInstance })
        {
            string path = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
            bool remote = mode == Mode.RemoteInstance;
            using var server = remote ? new RemoteTablesHandler(Path.Combine(path, "server")) : null;
            DBreezeEngine Open() => remote ? new DBreezeRemoteEngine(new DBreezeConfiguration
            {
                Storage = mode, DBreezeDataFolderName = "db", RICommunicator = new Loopback(server)
            }) : new DBreezeEngine(new DBreezeConfiguration { Storage = mode, DBreezeDataFolderName = path });

            using (var db = Open())
            {
                using (var tx = db.GetTransaction())
                {
                    tx.SynchronizeTables("docs", "side");
                    for (int i = 1; i <= 254; i++)
                        tx.TextInsert("docs", Id(i), "", "original");
                    tx.TextAppend("side", Id(900), "", "other");
                    tx.Commit();

                    for (int i = 255; i <= 261; i++)
                        tx.TextInsert("docs", Id(1000 + i), "", "discarded");
                    tx.Rollback();

                    for (int i = 255; i <= 518; i++)
                    {
                        tx.TextInsert("docs", Id(i), "", "original");
                        if (i == 256) tx.TextInsert("docs", Id(1), "", "replacement");
                        if (i == 512) tx.TextInsert("side", Id(901), "", "other");
                    }
                    tx.Commit();
                }
                Verify(db);
                if (mode == Mode.MEMORY) CheckWriterPath(db);
            }

            if (mode != Mode.MEMORY)
            {
                using var reopened = Open();
                Verify(reopened);
            }
        }
    }

    private static void Verify(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        var ids = tx.SelectTable<byte>("docs", 2, 0);
        var external = tx.SelectTable<byte>("docs", 1, 0);
        Check(ids.Count() == 518 && external.Count() == 518, "mapping counts");
        for (int i = 1; i <= 518; i++)
        {
            Check(ids.Select<int, byte[]>(i).Value.AsSpan().SequenceEqual(Id(i)), "internal ID");
            Check(external.Select<byte[], int>(Id(i)).Value == i, "external ID");
        }
        Check(tx.SelectTable<byte>("side", 1, 0).Select<byte[], int>(Id(901)).Value == 2, "independent table");
        Check(!tx.TextSearch("docs").BlockAnd("", "discarded").GetDocumentIDs().Any(), "rollback");
        Check(tx.TextSearch("docs").BlockAnd("", "replacement").GetDocumentIDs().Single()
            .AsSpan().SequenceEqual(Id(1)), "replace existing");
        Check(tx.TextSearch("docs").BlockAnd("", "original").GetDocumentIDs().Count() == 517, "index");
    }

    private static void CheckWriterPath(DBreezeEngine db)
    {
        // Seed the internal slot directly to move the active path away from the
        // maximum and exercise carries without constructing a huge bitmap.
        using var tx = db.GetTransaction();
        foreach (int top in new[] { 65535, 16777215, int.MaxValue - 1 })
        {
            var ids = tx.InsertTable<byte>("probe", 2, 0);
            ids.Insert(top - 1, Id(7));
            ids.Insert(top, Id(8));
            ids.Insert(1, Id(1));
            ids.Insert(2, Id(2));
            tx.TextInsert("probe", Id(9), "", "probe");
            Check(ids.Select<int, byte[]>(top + 1).Value.AsSpan().SequenceEqual(Id(9)), "rightmost key");
            tx.Rollback();
        }

        tx.TextInsert("probe", Id(1), "", "probe");
        tx.TextInsert("probe", Id(2), "", "probe");
        var slot = tx.InsertTable<byte>("probe", 2, 0);
        slot.Insert(9, Id(9));
        tx.TextInsert("probe", Id(10), "", "probe");
        Check(slot.Select<int, byte[]>(10).Value.AsSpan().SequenceEqual(Id(10)), "intervening insert");
        slot.Insert(int.MaxValue - 1, Id(20));
        slot.Insert(int.MaxValue, Id(21));
        bool overflow = false;
        try { tx.TextInsert("probe", Id(22), "", "overflow"); }
        catch (OverflowException) { overflow = true; }
        Check(overflow && !slot.Select<int, byte[]>(int.MinValue).Exists, "checked increment");
        tx.Rollback();
    }
}

