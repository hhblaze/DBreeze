using DBreeze;
using DBreeze.Transactions;
using System.Reflection;

// Exercise real evictions, not just a small batch which fits in the writer path.
internal static class InsertBranchTests
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static int BranchBytes(Transaction tx)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var unit = typeof(Transaction).GetField("_transactionUnit", flags)!.GetValue(tx)!;
        return (int)unit.GetType().GetField("DetachedBytes", flags)!.GetValue(unit)!;
    }

    internal static void Run(string root)
    {
        string path = Path.Combine(root, "branches-" + Guid.NewGuid().ToString("N"));
        foreach (bool disk in new[] { false, true })
        {
            using (var db = disk ? new DBreezeEngine(path) : new DBreezeEngine(
                new DBreezeConfiguration { Storage = DBreezeConfiguration.eStorage.MEMORY }))
            {
                ShortBatches(db);
                ImageBudget(db);
                Exercise(db);
                CheckCommitted(db);
                HeaderTransitions(db);
                MixedOperations(db);
                RandomRemovals(db);
                if (disk) ColdLeaves(db);
            }
            if (disk)
            {
                using var db = new DBreezeEngine(path);
                CheckCommitted(db);
                CheckHeaders(db);
                CheckMixed(db);
                CheckColdLeaves(db);
            }
        }
    }

    private static void RandomRemovals(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        for (int pass = 0; pass < 3; ++pass)
            for (int i = 0; i < Groups; ++i)
                tx.Insert("delete", Key(i, pass), new byte[] { (byte)pass });
        tx.Commit();
        for (int cycle = 0; cycle < 2; ++cycle)
        {
            for (int i = 0; i < Groups; ++i)
            {
                int key = Key(i, 0);
                tx.RemoveKey("delete", key, out bool removed, out byte[] deleted);
                Check(removed && deleted.SequenceEqual(new byte[] { 0 }), "removed value");
                tx.RemoveKey("delete", key, out removed);
                Check(!removed, "double delete");
                tx.RemoveKey("delete", key + 1);
                tx.RemoveKey("delete", key + 2);
            }
            Check(BranchBytes(tx) is > 0 and <= Budget, "removal budget");
            Task.Run(() =>
            {
                using var reader = db.GetTransaction();
                Check(reader.Count("delete") == Groups * 3 && reader.Select<int, byte[]>("delete", 1).Exists,
                    "reader observed uncommitted removal");
            }).GetAwaiter().GetResult();
            if (cycle == 0) tx.Rollback();
            else tx.Commit();
            Check(tx.Count("delete") == (cycle == 0 ? (ulong)Groups * 3 : 0), "removal count");
        }
    }

    private const int ColdGroups = 16384;
    private const int Passes = 24;
    private static int ColdKey(int i, int pass) => ((i * 4093) % ColdGroups) * 256 + pass;

    private static void ColdLeaves(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        tx.SynchronizeTables("cold", "cancel");
        foreach (string table in new[] { "cancel", "cold" })
        {
            int passes = table == "cancel" ? 5 : Passes;
            byte[] direct = null;
            for (int pass = 0; pass < passes; ++pass)
            {
                for (int i = 0; i < ColdGroups; ++i)
                {
                    int key = ColdKey(i, pass);
                    tx.Insert(table, key, key, out var link, out bool updated);
                    Check(!updated, "fresh leaf reported an update");
                    if (i == 42) direct = link;
                }
                Check(BranchBytes(tx) is > 0 and <= Budget, "cold leaf budget");
            }
            if (table == "cancel")
            {
                tx.Rollback();
                Check(BranchBytes(tx) == 0 && tx.Count(table) == 0, "queued leaf survived rollback");
                continue;
            }

            // Revisit queued slots before any writer read drains the cache.
            for (int i = 0; i < ColdGroups; i += 13)
            {
                int key = ColdKey(i, Passes - 1);
                tx.Insert(table, key, -1, out _, out bool updated, true);
                Check(updated, "duplicate on cold leaf");
                tx.RemoveKey(table, key, out bool removed);
                Check(removed, "queued leaf not found");
                tx.Insert(table, key, ~key, out _, out updated);
                Check(!updated, "deleted slot still occupied");
            }
            Check(tx.SelectDirect<int, int>(table, direct).Value == ColdKey(42, Passes - 1), "direct cold pointer");
            tx.Commit();
            Check(BranchBytes(tx) == 0, "leaked leaf pages after commit");
        }
    }

    private static void CheckColdLeaves(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        Check(tx.Count("cancel") == 0 && tx.Count("cold") == ColdGroups * Passes, "reopened counts");
        var changed = new bool[ColdGroups];
        for (int i = 0; i < ColdGroups; i += 13) changed[ColdKey(i, 0) >> 8] = true;
        int seen = 0;
        foreach (var row in tx.SelectForward<int, int>("cold"))
        {
            int pass = seen % Passes, group = seen / Passes;
            int key = group * 256 + pass;
            int value = pass == Passes - 1 && changed[group] ? ~key : key;
            Check(row.Key == key && row.Value == value, "reopened cold leaf");
            ++seen;
        }
        Check(seen == ColdGroups * Passes, "missing cold leaves");
    }

    private const int Budget = 16 * 1024 * 1024;

    private static void ShortBatches(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        for (int i = 0; i < 10; ++i)
        {
            tx.Insert("short", i * 256, 1);
            tx.Insert("short", i * 256 + 1, 1);
        }
        tx.Commit();

        // Visit existing sibling nodes in alternating directions on each write.
        for (int pass = 2; pass <= 4; ++pass)
        {
            for (int i = 0; i < 10; ++i)
            {
                int group = (i & 1) == 0 ? i / 2 : 9 - i / 2;
                tx.Insert("short", group * 256 + pass, pass);
            }
            Check(BranchBytes(tx) == 0, "short batch allocated a branch index");
            if (pass == 3) tx.Rollback();
            else tx.Commit();
        }
        Check(tx.Count("short") == 40, "short batch count");
        for (int i = 0; i < 10; ++i)
            Check(tx.Select<int, int>("short", i * 256 + 2).Value == 2 &&
                  !tx.Select<int, int>("short", i * 256 + 3).Exists &&
                  tx.Select<int, int>("short", i * 256 + 4).Value == 4, "short batch visibility");
    }

    private static void ImageBudget(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        // More than 3,640 branches. These fit when new, with room for a
        // second pass over every leaf. Reloaded nodes retain a before-image.
        for (int pass = 0; pass < 3; ++pass)
            for (int i = 0; i < Groups; ++i)
                tx.Insert("images", Key(i, pass), pass);
        int fresh = BranchBytes(tx);
        Check(fresh > 0 && fresh < 12 * 1024 * 1024, "new nodes charged as full images");
        tx.Commit();
        Check(BranchBytes(tx) == 0, "image charge after commit");

        for (int i = 0; i < Groups; ++i)
            tx.Insert("images", Key(i, 3), 3);
        int reloaded = BranchBytes(tx);
        Check(reloaded > fresh && reloaded <= Budget, "missing or excessive before-image charge");
        tx.Rollback();
        Check(BranchBytes(tx) == 0 && tx.Count("images") == Groups * 3, "image rollback");
        for (int i = 0; i < Groups; ++i)
            Check(tx.Select<int, int>("images", Key(i, 2)).Value == 2 &&
                  !tx.Select<int, int>("images", Key(i, 3)).Exists, "image data after rollback");
    }

    private const int Groups = 4096;
    private static int Key(int i, int pass) => ((i * 1811) % Groups) * 256 + pass;

    private static void Exercise(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        tx.SynchronizeTables("A", "B");
        using var child = tx.InsertTable("A", -1, 0);
        tx.Insert("A", -2, 1);
        child.Insert(-2, 1);
        tx.Insert("B", -2, 1);
        tx.Commit();

        for (int cycle = 0; cycle != 2; ++cycle)
        {
            byte[] direct = null;
            // Each tree would exceed the whole transaction budget on its own.
            for (int pass = 0; pass < 4; ++pass)
            {
                for (int i = 0; i < Groups; ++i)
                {
                    int k = Key(i, pass);
                    tx.Insert("A", k, k + cycle, out var link);
                    if (i == 42 && pass == 1) direct = link;
                    child.Insert(k, k + cycle + 1);
                    tx.Insert("B", k, k + cycle + 2);
                    if ((i & 127) == 0)
                        Check(BranchBytes(tx) <= Budget, "shared budget exceeded during evictions");
                }
            }

            int bytes = BranchBytes(tx);
            Check(bytes > Budget - 128 * 1024 && bytes <= Budget, "shared transaction budget");
            Task.Run(() =>
            {
                using var other = db.GetTransaction();
                using var view = other.SelectTable<int>("A", -1, 0);
                Check(other.Count("A") == 2 && other.Count("B") == 1, "reader saw draft count");
                Check(view.Select<int, int>(-2).Value == 1 && !view.Select<int, int>(Key(42, 1)).Exists,
                    "reader saw nested draft");
            }).GetAwaiter().GetResult();

            if (cycle == 0)
            {
                // No writer read before cancellation. Pending branches must not be published.
                tx.Rollback();
                Check(BranchBytes(tx) == 0 && tx.Count("A") == 2 && !child.Select<int, int>(Key(42, 1)).Exists,
                    "rollback did not restore both levels");
                continue;
            }

            int point = Key(42, 1);
            Check(tx.SelectDirect<int, int>("A", direct).Value == point + cycle, "direct after eviction");
            Check(child.Select<int, int>(point).Value == point + cycle + 1, "child after eviction");
            Check(tx.Select<int, int>("B", point).Value == point + cycle + 2, "second table");
            tx.Commit();
            Check(BranchBytes(tx) == 0, "leaked branch budget after commit");
        }

        // Rewrite committed nodes, including previously evicted ones. Disposal rolls back.
        for (int i = 0; i < Groups; ++i)
        {
            int k = Key(i, 2);
            tx.Insert("A", k, -1);
            child.Insert(k, -1);
            tx.Insert("B", k, -1);
        }
        Check(BranchBytes(tx) > 0, "update path not exercised");
        Task.Run(() => CheckCommitted(db)).GetAwaiter().GetResult();
    }

    private static void CheckCommitted(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        using var child = tx.SelectTable<int>("A", -1, 0);
        Check(tx.Count("A") == Groups * 4 + 2 && tx.Count("B") == Groups * 4 + 1, "committed counts");
        for (int pass = 0; pass != 4; ++pass)
        for (int i = 0; i != Groups; ++i)
        {
            int k = Key(i, pass);
            Check(tx.Select<int, int>("A", k).Value == k + 1, "committed parent");
            Check(tx.Select<int, int>("B", k).Value == k + 3, "committed side table");
            Check(child.Select<int, int>(k).Value == k + 2, "committed nested row");
        }
    }

    private static readonly byte[][] Keys = { Array.Empty<byte>(), new byte[] { 1 }, new byte[] { 1, 2 },
        Enumerable.Repeat((byte)2, 150).ToArray() };

    private static void HeaderTransitions(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        foreach (var k in Keys) tx.Insert("headers", k, new byte[256]);
        tx.Commit();
        foreach (var k in Keys)
        {
            tx.Insert("headers", k, new byte[256], out var original, out bool updated);
            Check(updated, "existing record");
            foreach (int length in new[] { 252, 1, 0, -1, 252 })
            {
                var value = length < 0 ? null : Enumerable.Repeat((byte)7, length).ToArray();
                tx.Insert("headers", k, value, out var addr);
                Check(original.SequenceEqual(addr), "reserved address changed");
                var actual = tx.SelectDirect<byte[], byte[]>("headers", addr).Value;
                Check((actual == null) == (value == null) && actual.AsSpan().SequenceEqual(value), "reserved value");
            }
            tx.Insert("headers", k, new byte[253], out var moved);
            Check(!original.SequenceEqual(moved), "growth must relocate");
        }
        tx.Rollback();
        foreach (var k in Keys)
        {
            Check(tx.Select<byte[], byte[]>("headers", k).Value.SequenceEqual(new byte[256]), "header rollback");
            tx.Insert("headers", k, new byte[128]);
            tx.Insert("headers", k, new byte[] { 7, 8, 9 });
        }
        tx.Commit();
    }

    private static void CheckHeaders(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        foreach (var k in Keys)
            Check(tx.Select<byte[], byte[]>("headers", k).Value.SequenceEqual(new byte[] { 7, 8, 9 }), "header reopen");
    }

    private static void MixedOperations(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        void Fill()
        {
            for (int i = 0; i < 2048; ++i)
                tx.Insert("mixed", (i * 73 % 64) * 256 + (i >> 6), new byte[] { 1, 2, 3 });
        }
        Fill();
        tx.RemoveAllKeys("mixed", false);
        Check(BranchBytes(tx) == 0 && tx.Count("mixed") == 0, "clear with detached branches");
        Fill();
        tx.InsertPart("mixed", 0, new byte[] { 8 }, 1);
        tx.RemoveKey("mixed", 256);
        tx.ChangeKey("mixed", 512, -1, out _, out bool changed);
        Check(changed && tx.SelectForward<int, byte[]>("mixed").Count() == 2047, "mutations and range");
        tx.Commit();
        Fill();
        tx.Rollback();
    }

    private static void CheckMixed(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        Check(tx.Count("mixed") == 2047 && tx.Select<int, byte[]>("mixed", -1).Exists &&
            !tx.Select<int, byte[]>("mixed", 256).Exists && !tx.Select<int, byte[]>("mixed", 512).Exists &&
            tx.Select<int, byte[]>("mixed", 0).Value.SequenceEqual(new byte[] { 1, 8, 3 }), "mixed reopen");
    }
}

