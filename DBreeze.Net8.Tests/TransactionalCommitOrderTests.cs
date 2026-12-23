using System.Reflection;
using DBreeze;
using DBreeze.Exceptions;
using DBreeze.LianaTrie;
using DBreeze.Storage;
using DBreeze.Transactions;

internal static class TransactionalCommitOrderTests
{
    internal static void Run(string testRoot)
    {
        foreach (var storage in new[] { DBreezeConfiguration.eStorage.MEMORY, DBreezeConfiguration.eStorage.DISK })
        {
            string path = Directory.CreateDirectory(Path.Combine(testRoot, "itr-" + Guid.NewGuid().ToString("N"))).FullName;
            using var config = new DBreezeConfiguration { Storage = storage, DBreezeDataFolderName = path };
            Direct(config);
            Journal(config);
            Nested(config);
            if (storage == DBreezeConfiguration.eStorage.DISK)
                RetryFailures(config);
        }
    }

    private static LTrie Open(DBreezeConfiguration config, string number)
    {
        return new LTrie(new StorageLayer(Path.Combine(config.DBreezeDataFolderName, number),
            new TrieSettings(), config)) { TableName = number };
    }

    private static void Direct(DBreezeConfiguration config)
    {
        using (var table = Open(config, "10000001"))
        {
            byte[] one = { 1 }, two = { 2 }, three = { 3 }, value = { 22 };
            table.Add(one, new byte[] { 99 });
            table.SingleCommit();

            long version = table.DtTableFixed;
            table.ITRCommitFinished();
            Check(version == table.DtTableFixed, "An empty finish changed the version.");
            table.Add(one, new byte[] { 11 });
            Expect<InvalidOperationException>(table.ITRCommitFinished);
            Check(version == table.DtTableFixed && Read(table, 1, true) == 99 && Read(table, 1, false) == 11,
                "Finishing before prepare changed the draft or the published state.");
            table.SingleCommit();
            Check(Read(table, 1, true) == 11, "The single commit lost the draft after rejection.");

            table.Add(two, value);
            table.ITRCommit();
            table.ITRCommit();
            Check(table.Count(true) == 1 && Read(table, 2, true) == null && Read(table, 2, false) == 22,
                "Repeating prepare changed the published reader root.");
            Expect<InvalidOperationException>(() => table.Add(three, value));
            Expect<InvalidOperationException>(() => table.AddPartially(ref one, ref value, 0, out _, out _));
            Expect<InvalidOperationException>(() => table.ChangeKey(ref two, ref three));
            Expect<InvalidOperationException>(() => table.Remove(ref one));
            Expect<InvalidOperationException>(() => table.RemoveAll(true));
            byte[] block = null;
            Expect<InvalidOperationException>(() => table.InsertDataBlock(ref block, ref value));
            Expect<InvalidOperationException>(table.SingleCommit);
            table.ITRCommitFinished();
            version = table.DtTableFixed;
            table.ITRCommitFinished();
            Check(version == table.DtTableFixed && table.Count(true) == 2 && Read(table, 2, true) == 22,
                "Finishing did not publish the prepared data exactly once.");

            table.Add(three, value);
            table.ITRCommit();
            table.SingleRollback();
            Check(table.Count(true) == 2 && Read(table, 3, false) == null, "SingleRollback left a prepared write.");
            table.Add(three, value);
            table.ITRCommit();
            table.ITRRollBack();
            Check(table.Count(true) == 2 && Read(table, 3, false) == null, "ITRRollBack left a prepared write.");
            table.Add(three, new byte[] { 33 });
            table.Commit();
            Check(table.Count(true) == 3 && Read(table, 3, true) == 33, "Rollback left the old reader root installed.");
        }

        if (config.Storage == DBreezeConfiguration.eStorage.DISK)
        {
            using var reopened = Open(config, "10000001");
            Check(reopened.Count(true) == 3 && Read(reopened, 1, true) == 11 &&
                Read(reopened, 2, true) == 22 && Read(reopened, 3, true) == 33,
                "The reopened file differs from the published state.");
        }
    }

    private static void Nested(DBreezeConfiguration config)
    {
        using var table = Open(config, "10000002");
        byte[] key = { 9 };
        using var first = table.GetTable(table.GetKey(key, false, true), ref key, 0, table, true, false);
        first.Insert(1, 41);
        table.SingleCommit();

        // This child was open and clean when its master was prepared.
        table.Add(new byte[] { 10 }, new byte[] { 61 });
        table.ITRCommit();
        Expect<InvalidOperationException>(() => first.Insert(2, 42));
        Expect<InvalidOperationException>(() =>
            table.GetTable(table.GetKey(key, false, true), ref key, 1, table, true, false).Dispose());
        Check(first.Select<int, int>(1).Value == 41 && !first.Select<int, int>(2).Exists,
            "The prepared master did not preserve the child reader.");
        table.ITRCommitFinished();
        first.Insert(2, 42);
        table.ITRCommit();
        table.ITRCommitFinished();
        Check(first.Select<int, int>(2).Value == 42, "A new child change was not published.");
    }

    private static void Journal(DBreezeConfiguration config)
    {
        using var journalConfiguration = new DBreezeConfiguration
        {
            Storage = config.Storage,
            DBreezeDataFolderName = Directory.CreateDirectory(Path.Combine(config.DBreezeDataFolderName, "engine")).FullName
        };
        using var engine = new DBreezeEngine(journalConfiguration);
        var journal = (TransactionsJournal)typeof(DBreezeEngine)
            .GetField("_transactionsJournal", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(engine)!;
        using var first = Open(config, "10000003");
        using var second = Open(config, "10000004");
        first.Add(new byte[] { 1 }, new byte[] { 21 });
        second.Add(new byte[] { 1 }, new byte[] { 22 });
        first.ITRCommit();
        ulong id = journal.GetTransactionNumber();
        journal.AddTableForTransaction(id, first);
        journal.AddTableForTransaction(id, second);
        Expect<InvalidOperationException>(() => journal.FinishTransaction(id));
        Check(Read(first, 1, true) == null, "A participant was published before validating the remaining participants.");
        journal.RemoveTransactionFromDictionary(id);
        id = journal.GetTransactionNumber();
        journal.AddTableForTransaction(id, first);
        journal.AddTableForTransaction(id, second);
        second.ITRCommit();
        journal.FinishTransaction(id);
        Check(Read(first, 1, true) == 21 && Read(second, 1, true) == 22, "The journal could not finish after prepare.");
    }

    private static void RetryFailures(DBreezeConfiguration config)
    {
        var hook = typeof(DBreezeEngine).Assembly.GetType("DBreeze.Storage.DurabilityTestHooks")!
            .GetField("Handler", BindingFlags.Static | BindingFlags.NonPublic);
        if (hook == null)
            return; // Release omits durability test callbacks.

        using var table = Open(config, "10000005");
        table.Add(new byte[] { 1 }, new byte[] { 11 });
        table.Commit();
        table.Add(new byte[] { 1 }, new byte[] { 22 });
        hook.SetValue(null, (Action<string>)(checkpoint =>
        {
            if (checkpoint == "transaction.participant-prepared")
                throw new IOException("Prepare interrupted.");
        }));
        try
        {
            Expect<DBreezeException>(table.ITRCommit);
            Expect<InvalidOperationException>(table.ITRCommitFinished);
            Expect<InvalidOperationException>(table.ITRCommit);
        }
        finally
        {
            hook.SetValue(null, null);
        }

        table.SingleRollback();
        Check(Read(table, 1, true) == 11, "Failed prepare did not roll back.");
        table.Add(new byte[] { 1 }, new byte[] { 33 });
        table.ITRCommit();
        int writes = 0, flushes = 0;
        hook.SetValue(null, (Action<string>)(checkpoint =>
        {
            if (checkpoint == "storage.zero-marker.written" && ++writes == 1)
                throw new IOException("Interrupted before flushing the marker.");
            if (checkpoint == "storage.zero-marker.flushed")
                flushes++;
        }));
        try
        {
            Expect<DBreezeException>(table.ITRCommitFinished);
            Expect<InvalidOperationException>(table.SingleRollback);
            Expect<InvalidOperationException>(table.ITRRollBack);
            Expect<InvalidOperationException>(() => table.Add(new byte[] { 2 }, new byte[] { 44 }));
            table.ITRCommitFinished();
            Check(writes == 2 && flushes == 1 && Read(table, 1, true) == 33,
                "The retry skipped a required rollback marker write or flush.");
        }
        finally
        {
            hook.SetValue(null, null);
        }
    }

    private static byte? Read(LTrie table, byte key, bool committed)
    {
        var row = table.GetKey(new[] { key }, committed, false);
        return row.Exists ? row.GetFullValue(committed).Single() : null;
    }

    private static void Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }
}
