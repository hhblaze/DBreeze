using DBreeze;
using DBreeze.Transactions;

internal static class RestoreTableTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static void Reject<T>(Action operation, string participant = null) where T : Exception
    {
        try { operation(); }
        catch (T ex) when (participant == null || ex.Message.Contains(participant, StringComparison.Ordinal)) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name} for {participant}");
    }

    private static string Folder(string root) =>
        Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;

    public static void Run(string root)
    {
        foreach (bool internalSource in new[] { true, false })
        {
            foreach (bool sameSize in new[] { false, true })
                Replace(Folder(root), internalSource, sameSize);
        }
        foreach (string name in new[] { "orders", "donor" })
        {
            foreach (string edit in new[] { "direct", "nested", "batch" })
                foreach (bool commit in new[] { false, true })
                    Pending(Folder(root), name, edit, commit);
        }
        Nested(Folder(root));
        ConsumedSource(Folder(root), reuse: false, rollback: false);
        ConsumedSource(Folder(root), reuse: true, rollback: false);
        ConsumedSource(Folder(root), reuse: true, rollback: true);
        foreach (bool alternative in new[] { false, true })
            foreach (bool zero in new[] { false, true })
                MissingFile(Folder(root), alternative, zero);
        MissingNameAndEmptyTable(Folder(root));
        RestoreSourceTests.Run(root);
        RestorePathTests.Run(root);
        RestoreNameTests.Run(root);
        RestorePublicationTests.Run(root);
        RestoreArchiveTests.Run(root);
        foreach (bool existing in new[] { false, true })
            foreach (string kind in new[] { "absent", "directory", "empty", "busy", "busy.rol", "busy.rhp", "valid", "emptyTable" })
                ExternalSource(Folder(root), existing, kind);
        foreach (string memory in new[] { "orders", "donor", "both", "all" })
            Memory(Folder(root), memory);
    }

    private static string SeedSource(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        tx.Insert("donor", 4, 44);
        tx.Insert("donor", 3, 33);
        tx.Commit();
        return db.Scheme.GetTablePathFromTableName("donor");
    }

    private static void AssertRows(Transaction tx, int last)
    {
        var keys = Enumerable.Range(3, last - 2).ToArray();
        Check(tx.Count("orders") == (ulong)keys.Length, "Stale count after replacement");
        foreach (bool readScope in new[] { false, true })
        {
            for (int i = 1; i <= 5; i++)
            {
                var row = tx.Select<int, int>("orders", i, readScope);
                Check(keys.Contains(i) ? row.Exists && row.Value == i * 11 : !row.Exists, $"Wrong row {i} after replacement");
            }
        }
        Check(tx.SelectForward<int, int>("orders").Select(r => r.Key).SequenceEqual(keys), "Wrong forward scan");
        Check(tx.SelectBackward<int, int>("orders").Select(r => r.Key).SequenceEqual(keys.Reverse()), "Wrong reverse scan");
        Check(tx.Min<int, int>("orders").Key == 3 && tx.Max<int, int>("orders").Key == last, "Wrong limits");
    }

    private static void Replace(string root, bool own, bool sameSize)
    {
        string home = Folder(root);
        string file = null;
        if (!own)
        {
            using var outside = new DBreezeEngine(Folder(root));
            file = SeedSource(outside);
        }

        using (var db = new DBreezeEngine(home))
        {
            if (own) file = SeedSource(db);
            using var tx = db.GetTransaction();
            tx.SynchronizeTables("orders", "donor", "RestoreLog");
            tx.Insert("orders", 1, 11);
            if (sameSize) tx.Insert("orders", 2, 22);
            tx.Insert("RestoreLog", "orders", "Started");
            tx.Commit();
            Check(tx.Select<int, int>("orders", 1, true).Value == 11, "Bad fixture");
            if (!own)
            {
                tx.Insert("orders", 8, 88);
                Reject<InvalidOperationException>(() => tx.RestoreTableFromTheOtherFile("orders", file), "orders");
                Check(File.Exists(file), "External donor moved on refusal");
                tx.Rollback();
            }

            tx.RestoreTableFromTheOtherFile("orders", own ? "donor" : file, own);
            Check(!File.Exists(file), "Donor was not consumed");
            AssertRows(tx, 4);
            tx.Insert("RestoreLog", "orders", "Done");
            tx.Commit();
            tx.Insert("orders", 5, 55);
            if (sameSize)
            {
                tx.Rollback();
                AssertRows(tx, 4);
                tx.Insert("orders", 5, 55);
            }
            tx.Commit();
            AssertRows(tx, 5);
        }
        using var reopened = new DBreezeEngine(home);
        using var read = reopened.GetTransaction();
        AssertRows(read, 5);
        Check(read.Select<string, string>("RestoreLog", "orders").Value == "Done", "Journal not committed");
    }

    private static void Pending(string path, string name, string edit, bool commit)
    {
        using var db = new DBreezeEngine(path);
        string source = SeedSource(db);
        using var tx = db.GetTransaction();
        tx.SynchronizeTables("orders", "donor", "RestoreLog");
        tx.Insert("orders", 1, 11);
        tx.Commit();
        if (edit == "nested") tx.InsertTable(name, 6, 0).Insert(8, 88);
        else if (edit == "batch") tx.InsertRandomKeySorter(name, 6, 66);
        else tx.Insert(name, 6, 66);
        Reject<InvalidOperationException>(() => tx.RestoreTableFromTheOtherFile("orders", "donor", true), name);
        Check(File.Exists(source), "Donor lost on refusal");
        if (commit) tx.Commit(); else tx.Rollback();
        Check(tx.Select<int, int>("orders", 1).Value == 11 && tx.Select<int, int>("donor", 3).Value == 33, "Lost original");
        bool Changed(string table) => edit == "nested"
            ? tx.SelectTable(table, 6, 0).Select<int, int>(8).Value == 88
            : tx.Select<int, int>(table, 6).Value == 66;
        Check(Changed(name) == commit, $"Wrong {edit} state before retry in {name}");
        tx.Insert("RestoreLog", "orders", "independent");
        tx.RestoreTableFromTheOtherFile("orders", "donor", true);
        tx.Commit();
        Check(Changed("orders") == (commit && name == "donor"), "Wrong state after retry");
        Check(tx.Select<string, string>("RestoreLog", "orders").Value == "independent", "Independent write lost");
    }

    private static void ConsumedSource(string path, bool reuse, bool rollback)
    {
        using (var db = new DBreezeEngine(path))
        {
            string file = SeedSource(db);
            using var tx = db.GetTransaction();
            tx.SynchronizeTables("RestoreLog", "orders", "donor");
            tx.Insert("orders", 1, 11);
            tx.Insert("RestoreLog", "orders", "Started");
            tx.Commit();
            Check(tx.Select<int, int>("donor", 3, true).Value == 33, "Missing source before replacement");

            tx.RestoreTableFromTheOtherFile("orders", "donor", true);
            Check(db.Scheme.IfUserTableExists("donor") && !File.Exists(file), "Wrong donor state");
            tx.Insert("RestoreLog", "orders", "Done");
            tx.Insert("orders", 5, 55);

            // Inspect the same set the coordinator sends to the journal. This also runs
            // against release builds without durability hooks.
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var unit = typeof(Transaction).GetField("_transactionUnit", flags).GetValue(tx);
            var active = unit.GetType().GetMethod("GetTransactionWriteTables");
            var reserved = unit.GetType().GetMethod("If_TableIsReservedForWrite");
            bool HasSource() => ((IEnumerable<DBreeze.Transactions.ITransactable>)active.Invoke(unit, null))
                .Any(table => table.TableName == "donor");
            Check(!HasSource(), "Consumed donor still participates in Commit");
            Check((bool)reserved.Invoke(unit, new object[] { "donor" }), "Lost reservation of consumed donor");
            tx.Commit();
            Check(!File.Exists(file), "Commit recreated donor");
            AssertRows(tx, 5);
            Reject<FileNotFoundException>(() => tx.RestoreTableFromTheOtherFile("orders", "donor", true));
            Check(!File.Exists(file), "Retry recreated donor");

            if (reuse)
            {
                tx.Insert("donor", 6, 66);
                Check(HasSource(), "A new write must rejoin the transaction");
                if (rollback) tx.Rollback(); else tx.Commit();
                Check(!tx.Select<int, int>("donor", 3, true).Exists, "Old donor leaked from the read cache");
            }
        }

        using var reopened = new DBreezeEngine(path);
        using var read = reopened.GetTransaction();
        AssertRows(read, 5);
        Check(read.Select<string, string>("RestoreLog", "orders").Value == "Done", "Journal state lost");
        if (reuse)
        {
            var row = read.Select<int, int>("donor", 6);
            Check(rollback ? !row.Exists : row.Exists && row.Value == 66, "Wrong state after donor reuse");
            Check(read.Count("donor") == (rollback ? 0UL : 1UL), "Unexpected rows in reused donor");
        }
        else
            Check(!File.Exists(reopened.Scheme.GetTablePathFromTableName("donor")), "Startup recreated donor");
    }

    private static void Nested(string path)
    {
        using (var db = new DBreezeEngine(path))
        using (var tx = db.GetTransaction())
        {
            tx.SynchronizeTables("orders", "donor");
            tx.InsertTable("orders", 9, 0).Insert(9, 99);
            tx.InsertTable("donor", 9, 0).Insert(1, 11);
            tx.Commit();
            using var previous = tx.SelectTable("orders", 9, 0);
            Check(previous.Select<int, int>(9).Value == 99, "Bad nested fixture");
            tx.RestoreTableFromTheOtherFile("orders", "donor", true);
            using var fresh = tx.SelectTable("orders", 9, 0);
            Check(!fresh.Select<int, int>(9).Exists && fresh.Select<int, int>(1).Value == 11, "Stale nested root");
            tx.InsertTable("orders", 9, 0).Insert(2, 22);
            tx.Commit();
        }
        using var reopened = new DBreezeEngine(path);
        using var read = reopened.GetTransaction();
        using var child = read.SelectTable("orders", 9, 0);
        Check(child.Count() == 2 && child.Select<int, int>(2).Value == 22 && child.Select<int, int>(1).Value == 11, "Lost child");
    }

    private static void MissingFile(string root, bool alternative, bool zero)
    {
        DBreezeEngine Open(string path)
        {
            var cfg = new DBreezeConfiguration { DBreezeDataFolderName = path };
            if (alternative) cfg.AlternativeTablesLocations.Add("donor", Path.Combine(path, "alt"));
            return new DBreezeEngine(cfg);
        }

        string seed = Folder(root), home = Folder(root), original;
        using (var fixture = Open(seed))
        {
            original = SeedSource(fixture);
            using var tx = fixture.GetTransaction();
            tx.Insert("orders", 1, 11);
            tx.Commit();
        }
        foreach (string f in Directory.GetFiles(seed, "*", SearchOption.AllDirectories))
        {
            string dest = Path.Combine(home, Path.GetRelativePath(seed, f));
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            if (f != original) File.Copy(f, dest);
            else if (zero) File.WriteAllBytes(dest, Array.Empty<byte>());
        }
        string donor = Path.Combine(home, Path.GetRelativePath(seed, original));
        string[] Snapshot() => new[] { donor, donor + ".rol", donor + ".rhp" }.Select(f => File.Exists(f)
            ? File.GetLastWriteTimeUtc(f).Ticks + "/" + Convert.ToHexString(File.ReadAllBytes(f)) : "-").ToArray();
        var before = Snapshot();
        using (var db = Open(home))
        using (var tx = db.GetTransaction())
        {
            tx.SynchronizeTables("orders", "donor");
            Reject<FileNotFoundException>(() => tx.RestoreTableFromTheOtherFile("orders", "donor", true));
            Check(tx.Select<int, int>("orders", 1).Value == 11, "Missing source replaced destination");
            tx.Insert("orders", 2, 22);
            tx.Commit();
        }
        Check(before.SequenceEqual(Snapshot()), "Changed missing or empty donor files");
    }

    private static void MissingNameAndEmptyTable(string path)
    {
        using var db = new DBreezeEngine(path);
        using var tx = db.GetTransaction();
        tx.SynchronizeTables("orders", "donor");
        Reject<FileNotFoundException>(() => tx.RestoreTableFromTheOtherFile("orders", "donor", true));
        Check(!db.Scheme.IfUserTableExists("orders") && !db.Scheme.IfUserTableExists("donor"), "Created missing table");
        tx.Insert("orders", 1, 11);
        tx.Insert("donor", 3, 33);
        tx.Commit();
        Reject<ArgumentException>(() => tx.RestoreTableFromTheOtherFile("orders", "orders", true));
        tx.RemoveKey("donor", 3);
        tx.Commit();
        tx.RestoreTableFromTheOtherFile("orders", "donor", true);
        tx.Rollback();
        Check(tx.Count("orders") == 0 && !tx.Select<int, int>("orders", 1).Exists, "Empty replacement lost on rollback");
    }

    private static void Memory(string path, string memory)
    {
        var cfg = new DBreezeConfiguration
        {
            Storage = memory == "all" ? DBreezeConfiguration.eStorage.MEMORY : DBreezeConfiguration.eStorage.DISK,
            DBreezeDataFolderName = path
        };
        if (memory is "orders" or "both") cfg.AlternativeTablesLocations.Add("orders", "");
        if (memory is "donor" or "both") cfg.AlternativeTablesLocations.Add("donor", "");
        using var db = new DBreezeEngine(cfg);
        using var tx = db.GetTransaction();
        tx.SynchronizeTables("orders", "donor");
        tx.Insert("orders", 1, 11);
        tx.Insert("donor", 2, 22);
        tx.Commit();
        Reject<NotSupportedException>(() => tx.RestoreTableFromTheOtherFile("orders", "donor", true));
        Check(tx.Select<int, int>("orders", 1).Value == 11 && tx.Select<int, int>("donor", 2).Value == 22, "Memory source or destination lost");
    }
    private static void ExternalSource(string root, bool existing, string kind)
    {
        string home = Folder(root);
        string file = Path.Combine(root, "donor");
        if (kind == "directory")
            file = Path.Combine(root, "missing", "donor");
        else if (kind is "absent" or "empty")
        {
            if (kind == "empty") File.WriteAllBytes(file, Array.Empty<byte>());
            File.WriteAllBytes(file + ".rol", new byte[] { 7, 8 });
            File.WriteAllBytes(file + ".rhp", new byte[] { 9 });
        }
        else
        {
            using var donor = new DBreezeEngine(Folder(root));
            file = SeedSource(donor);
            if (kind == "emptyTable")
            {
                using var clear = donor.GetTransaction();
                clear.RemoveKey("donor", 3);
                clear.RemoveKey("donor", 4);
                clear.Commit();
            }
        }

        bool replace = kind is "valid" or "emptyTable";
        string[] paths = { file, file + ".rol", file + ".rhp" };
        byte[][] before = paths.Select(f => File.Exists(f) ? File.ReadAllBytes(f) : null).ToArray();
        using (var db = new DBreezeEngine(home))
        {
            using var tx = db.GetTransaction();
            tx.SynchronizeTables("orders", "log");
            if (existing) tx.Insert("orders", 1, 11);
            tx.Insert("log", 1, 100);
            tx.Commit();
            tx.Insert("log", 2, 200);
            if (replace)
            {
                tx.RestoreTableFromTheOtherFile("orders", file);
                Check(!File.Exists(file) && !tx.Select<int, int>("orders", 1).Exists, "Source not consumed");
            }
            else
            {
                if (kind.StartsWith("busy", StringComparison.Ordinal))
                {
                    using var held = File.Open(file + kind.Substring(4), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                    Reject<IOException>(() => tx.RestoreTableFromTheOtherFile("orders", file));
                }
                else
                    Reject<FileNotFoundException>(() => tx.RestoreTableFromTheOtherFile("orders", file));

                Check(db.Scheme.IfUserTableExists("orders") == existing, "Failed external restore registered orders: " + kind);
                for (int i = 0; i < paths.Length; i++)
                    Check(before[i] == null ? !File.Exists(paths[i]) : File.ReadAllBytes(paths[i]).SequenceEqual(before[i]),
                        "Failed external restore modified " + paths[i]);
                if (existing)
                    Check(tx.Select<int, int>("orders", 1).Value == 11, "Failed external restore lost orders");
            }
            tx.Commit();
        }
        using var reopened = new DBreezeEngine(home);
        using var read = reopened.GetTransaction();
        Check(read.Select<int, int>("log", 2).Value == 200, "Independent commit lost");
        Check(reopened.Scheme.IfUserTableExists("orders") == (existing || replace), "Unexpected destination on reopen");
        if (kind == "valid") AssertRows(read, 4);
        else if (kind == "emptyTable") Check(read.Count("orders") == 0, "Empty table was not restored");
        else if (existing) Check(read.Select<int, int>("orders", 1).Value == 11, "Old data lost on reopen");
    }

}
