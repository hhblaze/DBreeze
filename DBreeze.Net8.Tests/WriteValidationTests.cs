using DBreeze;
using DBreeze.Exceptions;
using DBreeze.Transactions;
using DBreeze.LianaTrie;
using DBreeze.Storage;

internal static class WriteValidationTests
{
    private enum Case
    {
        NullPart, Insert, Partial, Remove, Change, MissingSource, LongSource, MaxKey,
        LongAndNull, InvalidOffset, ChildNull, ChildInsert, ChildChange, Retry, Rollback, Dispose
    }

    private static readonly byte[] Key = { 1 };
    private static readonly byte[] TooLong = new byte[ushort.MaxValue + 1];

    public static void Run(string root)
    {
        foreach (bool disk in new[] { false, true })
        {
            string path = Path.Combine(root, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            DirectRoot(Directory.CreateDirectory(Path.Combine(path, "direct")).FullName, disk);
            using (var db = new DBreezeEngine(new DBreezeConfiguration
            {
                Storage = disk ? DBreezeConfiguration.eStorage.DISK : DBreezeConfiguration.eStorage.MEMORY,
                DBreezeDataFolderName = path
            }))
            {
                NullInsertKeys(db);
                CheckInsertKeys(db);
                RenameToNull(db);
                CheckRename(db);
                RenameOverNested(db);
                ReadDuringRename(db);
                foreach (var scenario in Enum.GetValues<Case>())
                {
                    Write(db, scenario);
                    Verify(db, scenario);
                }
            }

            if (disk)
            {
                using var reopened = new DBreezeEngine(path);
                CheckInsertKeys(reopened);
                CheckRename(reopened);
                foreach (var scenario in Enum.GetValues<Case>())
                    Verify(reopened, scenario);
            }
        }
    }

    private static void ReadDuringRename(DBreezeEngine db)
    {
        foreach (bool rollback in new[] { false, true })
        foreach (bool edit in new[] { false, true })
        {
            string table = "read-rename-" + rollback + "-" + edit;
            using (var seed = db.GetTransaction())
            {
                using var a = seed.InsertTable(table, 2, 0);
                using var b = seed.InsertTable(table, 1, 0);
                a.Insert(1, 11);
                b.Insert(1, 22);
                seed.Commit();
            }

            using var tx = db.GetTransaction();
            using var source = edit ? tx.InsertTable(table, 2, 0) : null;
            source?.Insert(1, 111);
            tx.ChangeKey(table, 2, 1);
            using var opened = new ManualResetEventSlim();
            using var finished = new ManualResetEventSlim();
            var reader = Task.Factory.StartNew(() =>
            {
                using var other = db.GetTransaction();
                try
                {
                    using var a = other.SelectTable(table, 2, 0);
                    using var b = other.SelectTable(table, 1, 0);
                    if (a.Select<int, int>(1).Value != 11 || b.Select<int, int>(1).Value != 22)
                        throw new Exception("Reader saw the draft ChangeKey.");
                    opened.Set();
                    if (!finished.Wait(TimeSpan.FromSeconds(15)))
                        throw new TimeoutException();
                    if (rollback)
                    {
                        if (a.Select<int, int>(1).Value != 11 || b.Select<int, int>(1).Value != 22)
                            throw new Exception("Reader lost a restored parent.");
                    }
                    else
                    {
                        try
                        {
                            b.Select<int, int>(1);
                            throw new Exception("Old handle read the replacement.");
                        }
                        catch (InvalidOperationException) { }
                    }
                }
                finally { opened.Set(); }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            try
            {
                if (!opened.Wait(TimeSpan.FromSeconds(15)))
                    throw new TimeoutException();
                if (rollback) tx.Rollback();
                else tx.Commit();
            }
            finally
            {
                finished.Set();
                reader.GetAwaiter().GetResult();
            }
        }
    }

    private static void RenameOverNested(DBreezeEngine db)
    {
        foreach (bool rollback in new[] { false, true })
        foreach (string target in new[] { "b", "prefix", "" })
        {
            string table = "replace-" + rollback + "-" + target;
            using (var seed = db.GetTransaction())
            {
                using var first = seed.InsertTable(table, "from", 0);
                using var second = seed.InsertTable(table, target, 0);
                first.Insert(1, 11);
                second.Insert(1, 22);
                seed.Insert(table, "prefix-more", 33);
                seed.Commit();
            }

            using (var tx = db.GetTransaction())
            {
                using var source = tx.InsertTable(table, "from", 0);
                using var replaced = tx.InsertTable(table, target, 0);
                source.Insert(2, 111);
                replaced.Insert(2, 222);
                tx.ChangeKey(table, "from", target, out var address, out bool changed);
                if (!changed || !tx.Select<string, byte[]>(table, target).LinkToValue.SequenceEqual(address))
                    throw new Exception("ChangeKey returned the wrong parent address.");
                try
                {
                    replaced.Insert(4, 444);
                    throw new Exception("A replaced child remained writable.");
                }
                catch (InvalidOperationException) { }
                if (rollback)
                {
                    tx.Rollback();
                    replaced.Insert(3, 23);
                }
                source.Insert(3, 13);
                tx.Commit();
            }

            using var check = db.GetTransaction();
            using var moved = check.SelectTable(table, rollback ? "from" : target, 0);
            if (moved.Select<int, int>(1).Value != 11 || moved.Select<int, int>(3).Value != 13 ||
                moved.Select<int, int>(2).Value != (rollback ? 0 : 111) ||
                check.Select<string, byte[]>(table, "from").Exists != rollback ||
                check.Select<string, int>(table, "prefix-more").Value != 33)
                throw new Exception("Lost the renamed child or its sibling.");
            if (!rollback) continue;
            using var restored = check.SelectTable(table, target, 0);
            if (restored.Select<int, int>(1).Value != 22 || restored.Select<int, int>(2).Exists ||
                restored.Select<int, int>(3).Value != 23)
                throw new Exception("Rollback did not restore the replaced child.");
        }
    }

    private static void DirectRoot(string path, bool disk)
    {
        using var config = new DBreezeConfiguration
        {
            Storage = disk ? DBreezeConfiguration.eStorage.DISK : DBreezeConfiguration.eStorage.MEMORY,
            DBreezeDataFolderName = path
        };
        using var tree = new LTrie(new StorageLayer(Path.Combine(path, "1001"), new TrieSettings(), config));
        byte[] source = { 1 }, original = { 10, 11 }, pending = { 2 }, value = { 12 };
        byte[] invalid = TooLong;
        tree.Add(source, original);
        tree.Commit();
        var root = new LTrieRootNode(tree);
        root.AddKey(ref pending, ref value, out _, false);
        try
        {
            root.ChangeKey(ref source, ref invalid);
            throw new Exception("Direct ChangeKey accepted an oversized key.");
        }
        catch (DBreezeException e) when (e.Message == DBreezeException.Throw(DBreezeException.eDBreezeExceptions.KEY_IS_TOO_LONG).Message) { }

        if (root.RecordsCount != 2 || !root.GetKey(source, false, false).GetFullValue(false).SequenceEqual(original) ||
            !root.GetKey(pending, false, false).GetFullValue(false).SequenceEqual(value))
            throw new Exception("Direct ChangeKey lost its source or another write.");
        byte[] missing = null;
        ExpectNullKey(() => root.ChangeKey(ref source, ref missing));
        ExpectNullKey(() => root.ChangeKey(ref missing, ref source));
        ExpectNullKey(() => tree.ChangeKey(ref missing, ref source));
        if (root.RecordsCount != 2 || !root.GetKey(source, false, false).GetFullValue(false).SequenceEqual(original) ||
            !root.GetKey(pending, false, false).GetFullValue(false).SequenceEqual(value))
            throw new Exception("Direct ChangeKey removed a row on a null destination.");
        root.RollBack();
    }

    private static void ExpectNullKey(Action operation)
    {
        try
        {
            operation();
        }
        catch (DBreezeException e) when (e.Message == DBreezeException.Throw(DBreezeException.eDBreezeExceptions.KEY_CANT_BE_NULL).Message)
        {
            return;
        }

        throw new Exception("Write accepted a null key.");
    }

    private static void NullInsertKeys(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        ExpectNullKey(() => tx.Insert<string, int>("never-created", null, 1));
        ExpectNullKey(() => tx.InsertPart<byte[], int>("never-created", null, 1, 0));
        if (db.Scheme.IfUserTableExists("never-created"))
            throw new Exception("Invalid insertion created a table.");

        tx.SynchronizeTables("entries", "sibling");
        tx.Insert("entries", "foo", 11);
        using var slot = tx.InsertTable("entries", "parent", 0);
        slot.Insert("foo", 21);
        tx.Commit();

        tx.Insert("entries", "foo", 12);
        tx.Insert("sibling", 1, 31);
        slot.Insert("foo", 22);
        ExpectNullKey(() => tx.Insert<string, int>("entries", null, 1, out _, out _, true));
        ExpectNullKey(() => tx.InsertPart<string, int>("entries", null, 1, 0));
        ExpectNullKey(() => tx.Insert<int?, int>("entries", null, 1));
        ExpectNullKey(() => slot.Insert<string, int>(null, 1));
        ExpectNullKey(() => slot.InsertPart<byte[], int>(null, 1, 0));
        tx.Insert<string, byte[]>("entries", "nullable", null);
        tx.Insert("entries", "", new byte[] { 1, 2 });
        tx.InsertPart("entries", "", new byte[] { 3 }, 1);
        slot.Insert(Array.Empty<byte>(), 41);
        tx.Commit();

        tx.Insert("entries", "foo", 99);
        ExpectNullKey(() => tx.Insert<string, int>("entries", null, 1));
        tx.Rollback();
    }

    private static void CheckInsertKeys(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        using var slot = tx.SelectTable("entries", "parent", 0);
        var nullable = tx.Select<string, byte[]>("entries", "nullable");
        if (!nullable.Exists || nullable.Value != null || tx.Select<string, int>("entries", "foo").Value != 12 ||
            !tx.Select<string, byte[]>("entries", "").Value.SequenceEqual(new byte[] { 1, 3 }) ||
            tx.Select<int, int>("sibling", 1).Value != 31 || slot.Select<string, int>("foo").Value != 22 ||
            slot.Select<byte[], int>(Array.Empty<byte>()).Value != 41)
            throw new Exception("Unexpected data after null-key insertion.");
    }

    private static void RenameToNull(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        ExpectNullKey(() => tx.ChangeKey<string>("unopened", null, "bar"));
        ExpectNullKey(() => tx.ChangeKey<string>("unopened", "missing", null));
        ExpectNullKey(() => tx.ChangeKey<string>("unopened", null, null));
        if (db.Scheme.IfUserTableExists("unopened"))
            throw new Exception("Invalid ChangeKey opened a table.");
        tx.SynchronizeTables("names", "bytes", "other");
        tx.Insert("names", "foo", 11);
        tx.Insert("names", "foo.other", 12);
        tx.Insert("names", "", 13);
        tx.Insert("bytes", Key, 15);
        using var slot = tx.InsertTable("names", "parent", 0);
        slot.Insert("foo", 14);
        tx.Commit();

        tx.Insert("names", "prior", 16);
        tx.Insert("other", 1, 17);
        slot.Insert("prior", 18);
        ExpectNullKey(() => tx.ChangeKey<string>("names", "foo", null));
        ExpectNullKey(() => tx.ChangeKey<string>("names", "", null, out _));
        ExpectNullKey(() => tx.ChangeKey<string>("names", "parent", null, out _, out _));
        ExpectNullKey(() => slot.ChangeKey<string>("foo", null));
        ExpectNullKey(() => tx.ChangeKey<byte[]>("bytes", Key, null));

        ExpectNullKey(() => tx.ChangeKey<string>("names", "missing", null));
        ExpectNullKey(() => tx.ChangeKey<string>("names", null, "bar"));
        ExpectNullKey(() => slot.ChangeKey<string>(null, "bar"));
        ExpectNullKey(() => slot.ChangeKey<string>("missing", null));
        tx.ChangeKey("names", "missing", "bar", out var link, out bool changed);
        if (changed || link != null || tx.Select<string, int>("names", "foo").Value != 11 ||
            tx.Select<string, int>("names", "").Value != 13 || slot.Select<string, int>("foo").Value != 14)
            throw new Exception("Unexpected null destination result.");

        tx.ChangeKey("bytes", Key, Array.Empty<byte>(), out link, out changed);
        if (!changed || link == null || link.Length != 8 || link.All(b => b == 0))
            throw new Exception("A zero-length key must remain valid.");
        tx.Commit();

        tx.Insert("names", "foo", 99);
        ExpectNullKey(() => tx.ChangeKey<string>("names", "foo", null));
        tx.Rollback();
    }

    private static void CheckRename(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        using var child = tx.SelectTable("names", "parent", 0);
        if (tx.Count("names") != 5 || tx.Select<string, int>("names", "foo").Value != 11 ||
            tx.Select<string, int>("names", "foo.other").Value != 12 ||
            tx.Select<string, int>("names", "").Value != 13 ||
            tx.Select<string, int>("names", "prior").Value != 16 ||
            tx.Select<int, int>("other", 1).Value != 17 ||
            tx.Select<byte[], int>("bytes", Key).Exists ||
            tx.Select<byte[], int>("bytes", Array.Empty<byte>()).Value != 15 ||
            child.Select<string, int>("foo").Value != 14 || child.Select<string, int>("prior").Value != 18)
            throw new Exception("ChangeKey lost data after a null destination.");
    }

    private static void Write(DBreezeEngine db, Case scenario)
    {
        string table = scenario.ToString(), side = table + "-side";
        using var tx = db.GetTransaction();
        tx.SynchronizeTables(table, side);
        tx.Insert(table, Key, "abc");
        tx.Insert(side, 1, 123);
        using var child = tx.InsertTable(table, 3, 0);
        child.Insert(Key, "abc");
        tx.Commit();

        tx.Insert(table, Key, "def");
        tx.Insert(table, 9, 900);
        tx.Insert(side, 1, 456);
        child.Insert(Key, "ghi");

        if (scenario == Case.MaxKey)
        {
            var max = new byte[ushort.MaxValue];
            tx.Insert(table, max, 11);
            tx.InsertPart(table, max, 22, 0);
            if (tx.Select<byte[], int>(table, max).Value != 22)
                throw new Exception("Largest supported key was not updated.");
        }
        else if (scenario is Case.MissingSource or Case.LongSource)
        {
            byte[] from = scenario == Case.MissingSource ? new byte[] { 8 } : TooLong;
            byte[] to = scenario == Case.MissingSource ? TooLong : Key;
            tx.ChangeKey(table, from, to, out var link, out bool changed);
            if (changed || link != null)
                throw new Exception("Changed a missing key.");
        }
        else
        {
            try
            {
                switch (scenario)
                {
                    case Case.Insert: tx.Insert(table, TooLong, 1); break;
                    case Case.Partial: tx.InsertPart(table, TooLong, 1, 0); break;
                    case Case.Remove: tx.RemoveKey(table, TooLong); break;
                    case Case.Change: tx.ChangeKey(table, Key, TooLong); break;
                    case Case.LongAndNull: tx.InsertPart(table, TooLong, (int?)null, 1); break;
                    case Case.InvalidOffset: tx.InsertPart(table, Key, (int?)null, uint.MaxValue); break;
                    case Case.ChildNull: child.InsertPart(Key, (int?)null, 1); break;
                    case Case.ChildInsert: child.Insert(TooLong, 1); break;
                    case Case.ChildChange: child.ChangeKey(Key, TooLong); break;
                    default: tx.InsertPart(table, Key, (int?)null, 1); break;
                }
                throw new Exception($"Missing validation error for {scenario}.");
            }
            catch (ArgumentOutOfRangeException e) when (scenario == Case.InvalidOffset && e.ParamName == "startIndex") { }
            catch (DBreezeException e) when (scenario != Case.InvalidOffset)
            {
                var reason = scenario is Case.NullPart or Case.ChildNull or Case.Retry or Case.Rollback or Case.Dispose
                    ? DBreezeException.eDBreezeExceptions.PARTIAL_VALUE_CANT_BE_NULL
                    : DBreezeException.eDBreezeExceptions.KEY_IS_TOO_LONG;
                if (e.Message != DBreezeException.Throw(reason).Message)
                    throw;
            }
        }

        Check(tx, table, "def", true, false);
        if (scenario == Case.Retry)
            tx.InsertPart(table, Key, new byte[] { 88 }, 1);
        tx.Insert(table, 10, 1000);
        if (scenario == Case.Rollback)
            tx.Rollback();
        else if (scenario != Case.Dispose)
            tx.Commit();
    }

    private static void Verify(DBreezeEngine db, Case scenario)
    {
        using var tx = db.GetTransaction();
        bool committed = scenario is not (Case.Rollback or Case.Dispose);
        Check(tx, scenario.ToString(), committed ? scenario == Case.Retry ? "dXf" : "def" : "abc", committed, committed);
        if (scenario == Case.MaxKey && tx.Select<byte[], int>(scenario.ToString(), new byte[ushort.MaxValue]).Value != 22)
            throw new Exception("Largest supported key was lost.");
    }

    private static void Check(Transaction tx, string table, string value, bool edited, bool laterWrite)
    {
        using var child = tx.SelectTable(table, 3, 0);
        var earlier = tx.Select<int, int>(table, 9);
        var later = tx.Select<int, int>(table, 10);
        if (tx.Select<byte[], string>(table, Key).Value != value ||
            earlier.Exists != edited || (edited && earlier.Value != 900) ||
            later.Exists != laterWrite || (laterWrite && later.Value != 1000) ||
            tx.Select<int, int>(table + "-side", 1).Value != (edited ? 456 : 123) ||
            child.Select<byte[], string>(Key).Value != (edited ? "ghi" : "abc"))
            throw new Exception($"Wrong transaction state for {table}, expected {value}.");
    }
}
