using DBreeze;

internal static class RestoreNameTests
{
    internal static void Run(string root)
    {
        foreach (bool existing in new[] { false, true })
        foreach (bool alternate in new[] { false, true })
        foreach (bool rollback in new[] { false, true })
            ReadBeforeRetry(Path.Combine(root, Guid.NewGuid().ToString("N")), existing, alternate, rollback);
        RenameAndReuse(Path.Combine(root, Guid.NewGuid().ToString("N")));
        Reopen(Path.Combine(root, Guid.NewGuid().ToString("N")));
        foreach (bool registered in new[] { false, true })
        foreach (string action in new[] { "write", "delete", "replace", "restore", "target", "stage" })
        {
            if (registered && action == "stage") continue;
            ReallocatedDonor(Path.Combine(root, Guid.NewGuid().ToString("N")), registered, action);
        }
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    private static bool Absent(string file) =>
        !File.Exists(file) && !File.Exists(file + ".rol") && !File.Exists(file + ".rhp");

    private static void ReadBeforeRetry(string path, bool existing, bool alternate, bool rollback)
    {
        DBreezeEngine Open()
        {
            var cfg = new DBreezeConfiguration { DBreezeDataFolderName = path };
            if (alternate)
            {
                cfg.AlternativeTablesLocations.Add("orders", Path.Combine(path, "to"));
                cfg.AlternativeTablesLocations.Add("donor", Path.Combine(path, "from"));
            }
            return new DBreezeEngine(cfg);
        }

        string source, destination;
        using (var db = Open())
        {
            using (var tx = db.GetTransaction())
            {
                tx.SynchronizeTables("orders", "donor", "log");
                tx.Insert("donor", 2, 22);
                if (existing) tx.Insert("orders", 1, 11);
                tx.Commit();
                source = db.Scheme.GetTablePathFromTableName("donor");
                string before = db.Scheme.GetTablePathFromTableName("orders");
                Check(existing == (before.Length > 0), "Unexpected destination before restore");
                Check(tx.Select<int, int>("donor", 2, true).Value == 22, "Missing source");
                tx.RestoreTableFromTheOtherFile("orders", "donor", true);
                destination = db.Scheme.GetTablePathFromTableName("orders");
                Check(destination != source && File.Exists(destination) && (!existing || before == destination),
                    "The destination must have its own stable number");
                Check(db.Scheme.GetUserTableNamesStartingWith("").OrderBy(x => x).SequenceEqual(new[] { "donor", "orders" }),
                    "A restore must retain both names");
                Check(db.Scheme.GetTablePathFromTableName("donor") == source && Absent(source), "Wrong donor registration");
                if (rollback) tx.Rollback(); else tx.Commit();
                Check(tx.Count("donor") == 0, "Count kept the old donor");
                Check(Absent(source), "Count recreated the consumed donor");
                Check(!tx.Select<int, int>("donor", 2, true).Exists &&
                      !tx.SelectForward<int, int>("donor").Any() && Absent(source), "Read materialized the donor");
                tx.Insert("log", 3, 33);
                try
                {
                    tx.RestoreTableFromTheOtherFile("orders", "donor", true);
                    throw new Exception("Reading the donor enabled a second restore");
                }
                catch (FileNotFoundException) { }
                tx.Commit();
                Check(tx.Select<int, int>("orders", 2).Value == 22 && Absent(source), "Retry lost the destination");
            }
            using var next = db.GetTransaction();
            next.SynchronizeTables("orders", "donor");
            Check(!next.Select<int, int>("donor", 2).Exists && next.Count("donor") == 0 && Absent(source),
                "A new reader recreated the donor");
            next.Insert("donor", 4, 44);
            next.Commit();
            Check(next.Select<int, int>("donor", 4).Value == 44, "First new write not visible");
            Check(db.Scheme.GetTablePathFromTableName("donor") == source && File.Exists(source), "Changed donor number");
            if (rollback)
            {
                next.RemoveKey("donor", 4);
                next.Commit();
                next.RestoreTableFromTheOtherFile("orders", "donor", true);
                Check(next.Count("orders") == 0 && next.Count("donor") == 0 && Absent(source),
                    "A deliberately emptied donor must still be valid");
            }
        }

        using var reopened = Open();
        using var read = reopened.GetTransaction();
        Check(reopened.Scheme.GetTablePathFromTableName("orders") == destination &&
              reopened.Scheme.GetTablePathFromTableName("donor") == source, "Names changed on reopen");
        Check(read.Select<int, int>("log", 3).Value == 33, "Lost independent commit");
        Check(rollback ? read.Count("orders") == 0 && Absent(source)
                       : read.Select<int, int>("orders", 2).Value == 22 && read.Select<int, int>("donor", 4).Value == 44,
            "Wrong data after reopening");
    }

    private static void RenameAndReuse(string path)
    {
        using var db = new DBreezeEngine(path);
        string file;
        using (var tx = db.GetTransaction())
        {
            tx.SynchronizeTables("orders", "donor", "next");
            tx.Insert("donor", 2, 22);
            tx.Insert("next", 3, 33);
            tx.Commit();
            file = db.Scheme.GetTablePathFromTableName("donor");
            tx.RestoreTableFromTheOtherFile("orders", "donor", true);
        }
        db.Scheme.RenameTable("donor", "stage");
        using (var tx = db.GetTransaction())
            Check(tx.Count("stage") == 0 && Absent(file), "Renaming a consumed donor materialized its files");
        db.Scheme.RenameTable("next", "stage");
        using (var tx = db.GetTransaction())
        {
            tx.SynchronizeTables("orders", "stage");
            Check(tx.Select<int, int>("stage", 3).Value == 33, "Consumed name hid its replacement");
            tx.RestoreTableFromTheOtherFile("orders", "stage", true);
        }
        db.Scheme.DeleteTable("stage");
        using var reuse = db.GetTransaction();
        reuse.Insert("stage", 5, 55);
        reuse.Commit();
        Check(reuse.Select<int, int>("stage", 5).Value == 55 && reuse.Select<int, int>("orders", 3).Value == 33,
            "Reusing a deleted name affected another table");
    }

    private static void Reopen(string path)
    {
        string file;
        using (var db = new DBreezeEngine(path))
        using (var tx = db.GetTransaction())
        {
            tx.SynchronizeTables("orders", "donor");
            tx.Insert("donor", 2, 22);
            tx.Commit();
            file = db.Scheme.GetTablePathFromTableName("donor");
            tx.RestoreTableFromTheOtherFile("orders", "donor", true);
        }
        using var reopened = new DBreezeEngine(path);
        using var read = reopened.GetTransaction();
        Check(reopened.Scheme.IfUserTableExists("donor") && Absent(file), "Startup opened the donor");
        Check(read.Count("donor") == 0 && File.Exists(file), "Ordinary open after restart changed");
        Check(read.Select<int, int>("orders", 2).Value == 22, "Reopen lost the restored table");
    }

    // Two independent schemas may allocate the same number in an alternative
    // folder. After the move the old name owns no files at that path.
    private static void ReallocatedDonor(string path, bool registered, string action)
    {
        string main = Path.Combine(path, "main");
        string shared = Path.Combine(path, "shared");
        var rules = new Dictionary<string, string>
        {
            ["donor"] = shared, ["next"] = shared, ["stage"] = shared
        };
        var placement = new DBreeze.Deployment.VerifiedDiskPlacement(main, rules);
        DBreezeEngine Other()
        {
            var cfg = new DBreezeConfiguration { DBreezeDataFolderName = Path.Combine(path, "other") };
            cfg.AlternativeTablesLocations.Add("invoices", shared);
            return new DBreezeEngine(cfg);
        }
        static void Put(DBreezeEngine db, string name, int value)
        {
            using var tx = db.GetTransaction();
            tx.Insert(name, 1, value);
            tx.Commit();
        }
        static void Restore(DBreezeEngine db, string target, string source)
        {
            using var tx = db.GetTransaction();
            tx.SynchronizeTables(target, source);
            tx.RestoreTableFromTheOtherFile(target, source, true);
            tx.Commit();
        }

        string file;
        using (var seed = placement.Open(main, rules))
        {
            Put(seed, "donor", 71);
            Put(seed, "orders", 41);
            Put(seed, "next", 81);
            file = seed.Scheme.GetTablePathFromTableName("donor");
        }
        if (registered) placement.Register();
        using var a = registered ? placement.OpenRegistered(main, rules) : placement.Open(main, rules);
        Restore(a, "orders", "donor");
        Check(Absent(file), "Restore left donor files");
        using (var b = Other())
        {
            Put(b, "invoices", 51);
            Check(b.Scheme.GetTablePathFromTableName("invoices") == file, "Expected a reused number");
        }
        var files = new[] { file, file + ".rol", file + ".rhp" };
        var image = files.Select(File.ReadAllBytes).ToArray();
        string name = "donor";
        if (action == "stage")
        {
            a.Scheme.RenameTable(name, "stage");
            name = "stage";
        }
        using (var tx = a.GetTransaction())
            Check(tx.Count(name) == 0, "A read adopted a reallocated file");

        if (action == "delete")
            a.Scheme.DeleteTable(name);
        else if (action == "replace")
            a.Scheme.RenameTable("next", name);
        else
        {
            try
            {
                if (action == "restore") Restore(a, "orders", name);
                else if (action == "target") Restore(a, name, "next");
                else Put(a, name, 92);
                throw new InvalidOperationException("Reused an occupied donor: " + action);
            }
            catch (Exception ex) when (ex.GetBaseException() is IOException)
            {
                Check((ex.GetBaseException() is FileNotFoundException) == (action == "restore"),
                    "Unexpected donor error: " + ex);
            }
        }
        using (var tx = a.GetTransaction())
        {
            Check(tx.Select<int, int>("orders", 1).Value == 71, "Changed restored table");
            Check(tx.Select<int, int>(action == "replace" ? name : "next", 1).Value == 81, "Lost replacement");
            if (action != "replace") Check(tx.Count(name) == 0, "Lost consumed state");
        }
        Check(a.Scheme.IfUserTableExists(name) == (action != "delete"), "Wrong schema state");
        for (int i = 0; i < files.Length; i++)
            Check(image[i].SequenceEqual(File.ReadAllBytes(files[i])), "Modified the other table: " + action);

        using (var b = Other())
        {
            using (var tx = b.GetTransaction())
                Check(tx.Select<int, int>("invoices", 1).Value == 51, "Lost confirmed data");
            b.Scheme.DeleteTable("invoices");
        }
        if (action is "delete" or "replace") return;
        Put(a, name, 93);
        Check(a.Scheme.GetTablePathFromTableName(name) == file, "Changed donor number on retry");
        a.Scheme.DeleteTable(name);
        Check(Absent(file), "A successful write did not reclaim ownership");
    }
}
