using DBreeze;
using DBreeze.Storage.RemoteInstance;
using DBreeze.TextSearch;
using DBreeze.Transactions;
using DBreeze.Utils;
using Mode = DBreeze.DBreezeConfiguration.eStorage;

internal static class WabiRangeTests
{
    private sealed class Loopback(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] request) => handler.ParseProtocol(request);
    }

    internal static void Run(string root)
    {
        foreach (var storage in new[] { Mode.MEMORY, Mode.DISK, Mode.RemoteInstance })
        foreach (bool encrypted in new[] { false, true })
        {
            string path = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
            bool remote = storage == Mode.RemoteInstance;
            using var server = remote ? new RemoteTablesHandler(Path.Combine(path, "server")) : null;
            DBreezeEngine Open()
            {
                var config = new DBreezeConfiguration
                {
                    Storage = storage, DBreezeDataFolderName = remote ? "db" : path,
                    RICommunicator = remote ? new Loopback(server) : null,
                    TextSearchConfig = new DBreezeConfiguration.TextSearchConfiguration
                    {
                        UseTextEncryptor = encrypted,
                        TextEncryptor = new WabiStreamCrypto(new byte[16], new byte[16]),
                        MaximalWordSize = 5, QuantityOfWordsInBlock = 2, MinimalBlockReservInBytes = 128
                    }
                };
                return remote ? new DBreezeRemoteEngine(config) : new DBreezeEngine(config);
            }

            using (var db = Open())
            {
                using (var tx = db.GetTransaction())
                {
                    tx.TextInsert("terms", [50], "", "all alpha red");
                    tx.TextInsert("terms", [90], "", "all alpine red blue");
                    tx.TextInsert("terms", [60], "", "all alps green");
                    tx.TextInsert("terms", [50, 0], "", "all alpha red green");
                    tx.Commit();
                }
                Verify(db);
                if (storage == Mode.MEMORY)
                {
                    Dense(db);
                    AfterWriter(db);
                    FirstPage(db);
                }
            }
            if (storage != Mode.MEMORY)
            {
                using var db = Open();
                Verify(db);
            }
        }
    }

    private static void Verify(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        var search = tx.TextSearch("terms");
        var all = search.BlockAnd("", "all");
        Expect(all, "3200", "3C", "5A", "32");
        search.Descending = false;
        search.ExternalDocumentIdStart = [60];
        search.ExternalDocumentIdStop = [90];
        Expect(all, "5A", "3C");
        search.ExternalDocumentIdStart = [50];
        search.ExternalDocumentIdStop = [60];
        Expect(all, "32", "3C", "3200");
        search.ExternalDocumentIdStop = [50];
        Expect(all, "32");
        search.ExternalDocumentIdStart = [51];
        Expect(all);
        search.ExternalDocumentIdStart = null;
        search.ExternalDocumentIdStop = null;
        Expect(all, "32", "5A", "3C", "3200");

        var red = search.BlockAnd("", "red");
        var colors = search.BlockOr("", "blue").Or("", "green");
        Expect(red.And(colors, true), "5A", "3200");
        Expect(red.Exclude(colors, true), "32");
        Expect(red.Xor(colors, true), "32", "3C");
        Expect(red.Or(colors, true), "32", "5A", "3C", "3200");
        Expect(red.And(colors.And("", "missing"), true));
        var empty = search.BlockOr("", "x").Or("", "   ");
        if (!ReferenceEquals(red, red.And(empty, true)))
            throw new InvalidOperationException("Empty composite filter was applied.");

        foreach (int limit in new[] { 1, 2, 3, 4 })
        {
            var query = tx.TextSearch("terms");
            query.NoisyQuantity = limit;
            var hits = query.BlockOr("alp").GetDocumentIDs().Select(k => Convert.ToHexString(k)).ToArray();
            int words = (hits.Contains("32") ? 1 : 0) + (hits.Contains("5A") ? 1 : 0) + (hits.Contains("3C") ? 1 : 0);
            if (words != Math.Min(limit, 3) || query.SearchCriteriaIsNoisy != (limit <= 3) ||
                hits.Contains("32") != hits.Contains("3200"))
                throw new InvalidOperationException("Prefix limits must count words before documents.");
        }
    }

    private static void Dense(DBreezeEngine db)
    {
        byte[] ids = Enumerable.Range(0, 200).Select(i => (byte)(i * 73 % 200)).ToArray();
        using var tx = db.GetTransaction();
        foreach (byte id in ids)
            tx.TextInsert("dense", [id], "", id % 2 == 0 ? "all even" : "all");
        tx.Commit();
        var search = tx.TextSearch("dense");
        var all = search.BlockAnd("", "all");
        var even = all.And("", "even");
        foreach (bool descending in new[] { true, false })
        foreach (int low in new[] { -1, 0, 18, 180, 201 })
        foreach (int high in new[] { -1, 0, 19, 38, 199, 255 })
        {
            search.Descending = descending;
            byte[] lower = low < 0 ? null : [(byte)low];
            byte[] upper = high < 0 ? null : [(byte)high];
            search.ExternalDocumentIdStart = descending ? upper : lower;
            search.ExternalDocumentIdStop = descending ? lower : upper;
            var expected = (descending ? ids.Reverse() : ids).Where(id => id >= low && (high < 0 || id <= high));
            if (!all.GetDocumentIDs().Select(k => k.Single()).SequenceEqual(expected) ||
                !even.GetDocumentIDs().Select(k => k.Single()).SequenceEqual(expected.Where(id => id % 2 == 0)))
                throw new InvalidOperationException($"Unexpected WABI range {low}..{high}, descending={descending}");
        }
    }

    private static void AfterWriter(DBreezeEngine db)
    {
        using (var tx = db.GetTransaction())
        {
            for (int i = 1; i <= 192; i++)
                tx.TextInsert("ordered", [(byte)i], "", "all");
            tx.Commit();
        }
        byte[][] Range()
        {
            using var tx = db.GetTransaction();
            var search = tx.TextSearch("ordered");
            search.ExternalDocumentIdStart = [160];
            search.ExternalDocumentIdStop = [16];
            return search.BlockAnd("", "all").GetDocumentIDs().ToArray();
        }
        using (var tx = db.GetTransaction())
        {
            var first = tx.TextSearch("ordered");
            first.ExternalDocumentIdStart = [160];
            first.ExternalDocumentIdStop = [16];
            if (first.BlockAnd("", "all").GetDocumentIDs().Take(8).Count() != 8)
                throw new InvalidOperationException("Incomplete WABI page.");
        }
        if (Range().Length != 145 || Range().Length != 145)
            throw new InvalidOperationException("Ordered WABI interval.");
        using (var tx = db.GetTransaction())
        {
            var search = tx.TextSearch("ordered");
            var all = search.BlockAnd("", "all");
            search.ExternalDocumentIdStart = [41, 0];
            search.ExternalDocumentIdStop = [40];
            Expect(all, "29", "28");
            search.ExternalDocumentIdStart = [3];
            search.ExternalDocumentIdStop = null;
            Expect(all, "03", "02", "01");
            search.ExternalDocumentIdStart = null;
            search.ExternalDocumentIdStop = [191];
            Expect(all, "C0", "BF");
            search.ExternalDocumentIdStop = null;
            search.ExternalDocumentIdStart = [];
            Expect(all);
        }
        Task.Run(() =>
        {
            using var tx = db.GetTransaction();
            tx.TextInsert("ordered", [40, 0], "", "all");
            tx.Commit();
        }).GetAwaiter().GetResult();
        var result = Range();
        if (result.Length != 146 || !result[0].SequenceEqual(new byte[] { 40, 0 }))
            throw new InvalidOperationException("Reused document order after commit.");
    }

    private static void FirstPage(DBreezeEngine db)
    {
        foreach (bool descending in new[] { false, true })
        {
            string table = descending ? "suffix" : "prefix";
            byte[] ids = Enumerable.Range(1, 200).Select(i => (byte)i).ToArray();
            // The first page is ordered, the unseen part is not.
            int far = descending ? 0 : 199;
            (ids[far], ids[100]) = (ids[100], ids[far]);
            using (var tx = db.GetTransaction())
            {
                foreach (byte id in ids)
                    tx.TextInsert(table, [id], "", "all");
                tx.Commit();
            }
            using var read = db.GetTransaction();
            var search = read.TextSearch(table);
            search.Descending = descending;
            search.ExternalDocumentIdStart = [descending ? (byte)180 : (byte)20];
            search.ExternalDocumentIdStop = [descending ? (byte)20 : (byte)180];
            var all = search.BlockAnd("", "all");
            var expected = (descending ? ids.Reverse() : ids).Where(id => id >= 20 && id <= 180).ToArray();
            foreach (var key in all.GetDocumentIDs().Take(5))
                key[0] = 0;
            for (int i = 0; i < 2; i++)
                if (!all.GetDocumentIDs().Select(k => k.Single()).SequenceEqual(expected))
                    throw new InvalidOperationException("Partial scan was mistaken for a globally ordered index.");
        }
    }

    private static void Expect(SBlock block, params string[] expected)
    {
        var ids = block.GetDocumentIDs().Select(k => Convert.ToHexString(k)).ToArray();
        if (!ids.SequenceEqual(expected))
            throw new InvalidOperationException($"Expected {string.Join(",", expected)}, got {string.Join(",", ids)}");
    }
}
