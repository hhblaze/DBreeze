using DBreeze;
using DBreeze.Exceptions;
using System.Reflection;

internal static class ActiveTableTests
{
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidOperationException(reason);
    }

    static void Busy(Action action, string table)
    {
        try { action(); }
        catch (DBreezeException ex) when (ex.InnerException is InvalidOperationException error &&
            error.Message.EndsWith(": " + table, StringComparison.Ordinal)) { return; }
        throw new InvalidOperationException("Maintenance accepted a busy table: " + table);
    }

    static void Seed(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        tx.SynchronizeTables("from", "to");
        tx.Insert("from", 1, 100);
        tx.Insert("to", 1, 200);
        tx.Commit();
    }

    static DBreezeEngine Open(string path, int mode)
    {
        var config = new DBreezeConfiguration
        {
            DBreezeDataFolderName = path,
            Storage = mode == 0 ? DBreezeConfiguration.eStorage.MEMORY : DBreezeConfiguration.eStorage.DISK
        };
        if (mode == 2)
        {
            config.AlternativeTablesLocations.Add("from", "");
            config.AlternativeTablesLocations.Add("to", "");
            config.AlternativeTablesLocations.Add("new", "");
        }
        return new DBreezeEngine(config);
    }

    internal static void ProtectDestination(string root)
    {
        foreach (int mode in new[] { 0, 1, 2 })
        {
            string path = Path.Combine(root, Guid.NewGuid().ToString("N"));
            using var db = Open(path, mode);
            Seed(db);
            string source = db.Scheme.GetTablePathFromTableName("from");
            string dest = db.Scheme.GetTablePathFromTableName("to");
            using (var tx = db.GetTransaction())
            {
                tx.ReadVisibilityScopeModifier_GenerateNewTableForRead = true;
                for (int i = 0; i < 3; i++)
                    Check(tx.Select<int, int>("to", 1, true).Value == 200, "Wrong reader value.");
                tx.Insert("to", 2, 203);
                Task maintenance = Task.Run(() =>
                {
                    Busy(() => db.Scheme.DeleteTable("to"), "to");
                    Busy(() => db.Scheme.RenameTable("from", "to"), "to");
                    db.Scheme.RenameTable("absent", "to");
                    db.Scheme.RenameTable("to", "to");
                });
                Check(maintenance.Wait(Limit), "Maintenance waited for a busy destination.");
                Check(db.Scheme.GetTablePathFromTableName("from") == source &&
                    db.Scheme.GetTablePathFromTableName("to") == dest, "A participant changed on failure.");
                tx.Commit();
                Busy(() => db.Scheme.DeleteTable("to"), "to");
                tx.Insert("to", 3, 304);
                tx.Rollback();
            }
            using (var read = db.GetTransaction())
            {
                var lazy = read.Select<int, int>("to", 2);
                Busy(() => db.Scheme.RenameTable("from", "to"), "to");
                Check(lazy.Value == 203 && !read.Select<int, int>("to", 3).Exists, "Lost Commit or Rollback.");
            }
            db.Scheme.RenameTable("from", "to");
            using (var read = db.GetTransaction())
                Check(read.Count("to") == 1 && read.Select<int, int>("to", 1).Value == 100, "Retry failed.");
            db.Scheme.DeleteTable("to");
            Check(!db.Scheme.IfUserTableExists("to") && !db.Scheme.IfUserTableExists("from")
                && db.DBisOperable, "Unexpected schema after release.");
        }
    }

    internal static void ProtectSource(string root)
    {
        foreach (int mode in new[] { 0, 1, 2 })
        {
            string path = Path.Combine(root, Guid.NewGuid().ToString("N"));
            using var db = Open(path, mode);
            Seed(db);
            Task own = Task.Run(() =>
            {
                using var owner = db.GetTransaction();
                owner.SynchronizeTables("from", "to");
                owner.Insert("from", 2, 103);
                owner.Select<int, int>("to", 1, true);
                Busy(() => db.Scheme.RenameTable("from", "new"), "from");
                Busy(() => db.Scheme.RenameTable("from", "to"), "to");
                Busy(() => db.Scheme.DeleteTable("from"), "from");
                owner.Commit();
            });
            Check(own.Wait(Limit), "Maintenance waited on its own transaction.");
            using var started = new ManualResetEventSlim();
            Task move;
            using (var tx = db.GetTransaction())
            {
                tx.Insert("from", 3, 104);
                move = Task.Factory.StartNew(() =>
                {
                    started.Set();
                    db.Scheme.RenameTable("from", "new");
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                Check(started.Wait(Limit) && !move.Wait(100), "Source moved while still acquired.");
                tx.Commit();
                Check(tx.Select<int, int>("from", 3).Value == 104, "Source disappeared before Dispose.");
            }
            Check(move.Wait(Limit), "Rename did not resume.");
            using var check = db.GetTransaction();
            Check(!db.Scheme.IfUserTableExists("from") && check.Count("new") == 3 &&
                check.Select<int, int>("new", 2).Value == 103 && check.Select<int, int>("new", 3).Value == 104,
                "Rename lost source rows.");
        }
    }

    internal static void ReleaseAbortedTransaction(string root)
    {
        foreach (bool disk in new[] { false, true })
        {
            using var db = new DBreezeEngine(new DBreezeConfiguration
            {
                DBreezeDataFolderName = Path.Combine(root, Guid.NewGuid().ToString("N")),
                Storage = disk ? DBreezeConfiguration.eStorage.DISK : DBreezeConfiguration.eStorage.MEMORY,
                NotifyAhead_WhenWriteTablePossibleDeadlock = true
            });
            Task sequence = Task.Run(() =>
            {
                using var old = db.GetTransaction();
                old.Insert("orders", 1, 111);
                old.Commit();
                old.Insert("orders", 2, 222);
                try
                {
                    old.Insert("unreserved", 1, 1);
                    throw new Exception("Expected automatic termination.");
                }
                catch (DBreezeException) { }

                // The failed transaction is no longer registered. No manual Dispose
                // should be necessary to release its tables before maintenance.
                db.Scheme.RenameTable("orders", "saved");
                using var current = db.GetTransaction();
                current.Insert("saved", 3, 333);
                old.Dispose();
                current.Commit();
            });
            Check(sequence.Wait(Limit), "An aborted transaction held its source table.");
            using var read = db.GetTransaction();
            Check(read.Count("saved") == 2 && read.Select<int, int>("saved", 1).Value == 111 &&
                !read.Select<int, int>("saved", 2).Exists && read.Select<int, int>("saved", 3).Value == 333,
                "Automatic release lost a row, retained a draft or stopped a later writer.");
        }
    }

    internal static void ReadDuringMaintenance(string root)
    {
        string path = Path.Combine(root, Guid.NewGuid().ToString("N"));
        using (var original = Open(path, 1))
            Seed(original);

        using var db = Open(path, 1);
        var hooks = typeof(DBreezeEngine).Assembly.GetType("DBreeze.Storage.DurabilityTestHooks", true);
        var handler = hooks.GetField("Handler", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new Exception("Test requires durability hooks.");
        object previous = handler.GetValue(null);
        try
        {
            bool removed = false;
            using (var tx = db.GetTransaction())
            {
                handler.SetValue(null, (Action<string>)(point =>
                {
                    if (point != "scheme.open.before-recheck" || removed) return;
                    removed = true;
                    db.Scheme.DeleteTable("from");
                }));
                Check(!tx.Select<int, int>("from", 1).Exists && removed &&
                    !db.Scheme.IfUserTableExists("from"), "Read recreated a deleted table.");
            }

            using var late = db.GetTransaction();
            bool ended = false;
            handler.SetValue(null, (Action<string>)(point =>
            {
                if (point != "scheme.open.before-register" || ended) return;
                ended = true;
                late.Dispose();
            }));
            try
            {
                late.Select<int, int>("to", 1);
                throw new Exception("Read registration outlived its transaction.");
            }
            catch (ObjectDisposedException) when (ended) { }
            db.Scheme.DeleteTable("to");
            Check(!db.Scheme.IfUserTableExists("to") && db.DBisOperable, "Late read retained a table.");
        }
        finally { handler.SetValue(null, previous); }
    }
}
