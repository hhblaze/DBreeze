using DBreeze;
using DBreeze.Exceptions;
using DBreeze.Transactions;

internal static class TransactionOwnerTests
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static DBreezeEngine Memory() => new DBreezeEngine(new DBreezeConfiguration
    {
        Storage = DBreezeConfiguration.eStorage.MEMORY,
        NotifyAhead_WhenWriteTablePossibleDeadlock = true
    });

    private static Task Worker(Action action) => Task.Factory.StartNew(action,
        CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    public static void OwnerAndSessions()
    {
        using var db = Memory();
        foreach (bool locked in new[] { false, true })
        {
            using var ready = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            using var attempted = new ManualResetEventSlim();
            using var cleaned = new ManualResetEventSlim();
            using var first = locked ? db.GetTransaction(eTransactionTablesLockTypes.EXCLUSIVE, "first")
                : db.GetTransaction();
            int key = locked ? 1 : 0;
            first.Insert("first", key, 11);
            int peerId = 0;
            var peer = Worker(() =>
            {
                using var second = locked ? db.GetTransaction(eTransactionTablesLockTypes.EXCLUSIVE, "second")
                    : db.GetTransaction();
                peerId = second.ManagedThreadId;
                second.Insert("second", key, 22);
                ready.Set();
                Check(release.Wait(TimeSpan.FromSeconds(15)), "Peer timed out.");
                try
                {
                    first.Insert("first", 3, 33);
                    throw new InvalidOperationException("Reassigning the field transferred a transaction.");
                }
                catch (DBreezeException) { }
                attempted.Set();
                Check(cleaned.Wait(TimeSpan.FromSeconds(15)), "Cleanup timed out.");
                second.Commit();
            });
            try
            {
                Check(ready.Wait(TimeSpan.FromSeconds(10)), "Peer did not start.");
                first.ManagedThreadId = peerId;
                Check(first.Select<int, int>("first", key).Value == 11, "Lost own draft.");
                first.Commit();
                first.Insert("first", key, 44);
                first.Rollback();
                release.Set();
                Check(attempted.Wait(TimeSpan.FromSeconds(10)), "Peer did not attempt the write.");
                Worker(first.Dispose).WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
                cleaned.Set();
                peer.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            }
            finally
            {
                release.Set();
                cleaned.Set();
            }
            first.Dispose();
            using var next = db.GetTransaction();
            next.ManagedThreadId = -1;
            Check(next.Select<int, int>("first", key).Value == 11 &&
                next.Select<int, int>("second", key).Value == 22, "Wrong transaction committed.");
            next.Dispose();
            Worker(() =>
            {
                using var again = db.GetTransaction(eTransactionTablesLockTypes.EXCLUSIVE, "first", "second");
            }).WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        }
        using var last = db.GetTransaction();
    }

    public static void SorterOwnership()
    {
        using var db = Memory();
        using var other = Memory();
        foreach (string op in new[] { "commit", "rollback", "dispose" })
        foreach (string replacement in new[] { "other", "empty", "null" })
        {
            string table = op + replacement;
            using var donor = other.GetTransaction();
            donor.InsertRandomKeySorter(table, 3, 33);
            using (var tx = db.GetTransaction())
            {
                var original = tx.RandomKeySorter;
                tx.InsertRandomKeySorter(table, 1, 11);
                tx.InsertRandomKeySorter(table, 5, 55);
                var assigned = replacement == "other" ? donor.RandomKeySorter :
                    replacement == "empty" ? new RandomKeySorter() : null;
                tx.RandomKeySorter = assigned;
                tx.RemoveRandomKeySorter(table, 5);
                tx.InsertRandomKeySorter(table, 2, 22);
                if (op == "commit") tx.Commit();
                if (op == "rollback") tx.Rollback();
                if (op != "dispose")
                {
                    Check(ReferenceEquals(assigned, tx.RandomKeySorter), "Public field assignment lost.");
                    original.Insert(table, 4, 44);
                    tx.Commit();
                }
            }

            Check(!donor.Select<int, int>(table, 3).Exists, "Another transaction flushed the donor.");
            donor.Commit();
            Check(donor.Count(table) == 1 && donor.Select<int, int>(table, 3).Value == 33,
                "Another transaction changed the donor queue.");
            using var check = db.GetTransaction();
            var expected = op == "commit" ? new[] { 1, 2, 4 } :
                op == "rollback" ? new[] { 4 } : Array.Empty<int>();
            Check(check.SelectForward<int, int>(table).Select(r => r.Key).SequenceEqual(expected),
                "Foreign sorter changed the local transaction.");
        }
    }

    public static void CommitParticipants(string root)
    {
        foreach (bool disk in new[] { false, true })
        {
            string folder = Path.Combine(root, Guid.NewGuid().ToString("N"));
            using var db = disk ? new DBreezeEngine(folder) : Memory();
            using (var tx = db.GetTransaction())
            {
                tx.SynchronizeTables("onlyReserved", "one", "skip", "two", "three", "absent");
                tx.Commit();
                tx.Rollback();
                tx.Insert("two", 1, 22);
                tx.Commit();
                tx.Insert("two", 1, 0);
                tx.Rollback();
                tx.Insert("one", 1, 11);
                tx.InsertRandomKeySorter("three", 1, 33);
                tx.Commit();
                foreach (string name in new[] { "one", "two", "three" })
                    tx.Insert(name, 1, 0);
                tx.Rollback();
                tx.Commit();
            }
            if (disk) db.Dispose();
            using var reopened = disk ? new DBreezeEngine(folder) : null;
            var engine = reopened ?? db;
            using var reader = engine.GetTransaction();
            int value = 0;
            foreach (string name in new[] { "one", "two", "three" })
                Check(reader.Select<int, int>(name, 1).Value == (value += 11), "Missed a participant.");
            foreach (string name in new[] { "onlyReserved", "skip", "absent" })
                Check(!engine.Scheme.IfUserTableExists(name), "Reservation created a table.");
        }
    }

    private static void Rejected<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }

    public static void StaleTransaction(string root)
    {
        foreach (bool disk in new[] { false, true })
        foreach (bool disposeFirst in new[] { false, true })
        foreach (bool commit in new[] { true, false })
        {
            string folder = Path.Combine(root, Guid.NewGuid().ToString("N"));
            using var db = disk ? new DBreezeEngine(new DBreezeConfiguration
            {
                Storage = DBreezeConfiguration.eStorage.DISK, DBreezeDataFolderName = folder,
                NotifyAhead_WhenWriteTablePossibleDeadlock = true
            }) : Memory();
            using var a = db.GetTransaction();
            a.Insert("orders", 1, 11);
            a.Commit();
            a.Insert("orders", 2, 22);
            a.Select<int, int>("orders", 1);
            if (disposeFirst)
                a.Dispose();
            else
                Rejected<DBreezeException>(() => a.Insert("unreserved", 1, 11));

            using (var b = db.GetTransaction())
            {
                b.Insert("orders", 3, 33);
                Rejected<DBreezeException>(() => a.Insert("orders", 4, 44));
                Rejected<DBreezeException>(() => a.Insert("other", 4, 44));
                Rejected<DBreezeException>(() => a.Select<int, int>("orders", 3));
                Rejected<DBreezeException>(() => a.InsertRandomKeySorter("orders", 4, 44));
                Rejected<DBreezeException>(() => a.SynchronizeTables("other"));
                if (commit) Rejected<DBreezeException>(a.Rollback);
                else Rejected<DBreezeException>(a.Commit);
                a.Dispose();
                if (commit) b.Commit(); else b.Rollback();
            }

            if (disk) db.Dispose();
            using var next = disk ? new DBreezeEngine(folder) : null;
            using var check = (next ?? db).GetTransaction();
            int[] expected = commit ? new[] { 1, 3 } : new[] { 1 };
            Check(check.SelectForward<int, int>("orders").Select(r => r.Key).SequenceEqual(expected),
                "A previous transaction modified its successor's work.");
        }
    }

    public static void FailedSession()
    {
        using var db = Memory();
        Worker(() =>
        {
            using var first = db.GetTransaction(eTransactionTablesLockTypes.EXCLUSIVE, "s");
            first.Insert("a", 1, 11);
            Rejected<DBreezeException>(() => first.Insert("b", 1, 11));
            Rejected<DBreezeException>(() => db.GetTransaction(eTransactionTablesLockTypes.EXCLUSIVE, "s").Dispose());
            using (var successor = db.GetTransaction())
            {
                successor.Insert("c", 1, 33);
                Worker(first.Dispose).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                successor.Commit();
            }
            using var again = db.GetTransaction(eTransactionTablesLockTypes.EXCLUSIVE, "s");
            Check(again.Select<int, int>("c", 1).Value == 33, "Lost successor after locked transaction.");
        }).WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
    }

    public static void SessionArguments()
    {
        using var db = Memory();
        foreach (var mode in new[] { eTransactionTablesLockTypes.SHARED, eTransactionTablesLockTypes.EXCLUSIVE })
        {
            Rejected<ArgumentNullException>(() => db.GetTransaction(mode, new string[] { "x", null }).Dispose());
            Rejected<ArgumentNullException>(() => db.GetTransaction(mode, (string[])null).Dispose());
            foreach (string invalid in new[] { "", "#", "x#/", "x#bad" })
                Rejected<DBreezeException>(() => db.GetTransaction(mode, "x", invalid).Dispose());
            using var valid = db.GetTransaction(mode, "users#/name", "a*", "b$", "other");
            Worker(() =>
            {
                using var independent = db.GetTransaction(mode, "different");
                independent.Insert("different", 1, 1);
                independent.Commit();
            }).WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        }
        foreach (int mode in new[] { -1, 2 })
            Rejected<ArgumentOutOfRangeException>(() => db.GetTransaction((eTransactionTablesLockTypes)mode, "t").Dispose());
        using var noTables = db.GetTransaction(eTransactionTablesLockTypes.SHARED);
    }
}
