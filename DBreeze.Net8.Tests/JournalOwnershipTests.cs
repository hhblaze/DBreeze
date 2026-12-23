using DBreeze;
using DBreeze.Storage.RemoteInstance;
using DBreeze.Transactions;
using System.Text;

internal static class JournalOwnershipTests
{
    private sealed class Participant(string name, Action finish) : ITransactable
    {
        public string TableName { get; set; } = name;
        public void ITRCommitFinished() => finish();
        public void ITRCommit() => throw new NotSupportedException();
        public void ITRRollBack() => throw new NotSupportedException();
        public void SingleCommit() => throw new NotSupportedException();
        public void SingleRollback() => throw new NotSupportedException();
        public void ModificationThreadId(int id) { }
        public void TransactionIsFinished(int id) { }
    }

    private static void Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}.");
    }

    internal static void FinishOnce()
    {
        using var db = new DBreezeEngine(new DBreezeConfiguration { Storage = DBreezeConfiguration.eStorage.MEMORY });
        using var journal = new TransactionsJournal(db);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        int calls = 0;
        var participant = new Participant("one", () =>
        {
            if (Interlocked.Increment(ref calls) != 1)
                throw new Exception("Participant repeated.");
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(10)))
                throw new TimeoutException();
        });

        journal.AddTableForTransaction(1, participant);
        var first = Task.Run(() => journal.FinishTransaction(1));
        try
        {
            if (!entered.Wait(TimeSpan.FromSeconds(10)))
                throw new TimeoutException();
            Expect<InvalidOperationException>(() => journal.FinishTransaction(1));
            Expect<InvalidOperationException>(() => journal.RemoveTransactionFromDictionary(1));
            Expect<InvalidOperationException>(() => journal.AddTableForTransaction(1, participant));
            journal.AddTableForTransaction(2, new Participant("other", () => calls += 10));
            journal.FinishTransaction(2);
        }
        finally
        {
            release.Set();
            first.GetAwaiter().GetResult();
        }
        journal.FinishTransaction(1);
        if (calls != 11)
            throw new Exception("Finishing a different transaction must remain possible.");

        string trace = "";
        journal.AddTableForTransaction(1, new Participant("a", () => trace += "A"));
        journal.AddTableForTransaction(1, new Participant("a", () => trace += "duplicate"));
        journal.AddTableForTransaction(1, new Participant("b", () =>
        {
            trace += "B";
            Expect<InvalidOperationException>(() => journal.AddTableForTransaction(1, participant));
            if (trace == "AB")
                throw new IOException("Retry B");
        }));
        journal.AddTableForTransaction(1, new Participant("c", () => trace += "C"));
        Expect<IOException>(() => journal.FinishTransaction(1));
        Expect<InvalidOperationException>(() => journal.RemoveTransactionFromDictionary(1));
        journal.FinishTransaction(1);
        journal.FinishTransaction(1);
        if (trace != "ABBC")
            throw new Exception("Retry must resume at the failed participant.");
    }

    private sealed class Link(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        internal int Opens;
        public byte[] Send(byte[] packet)
        {
            if (packet[1] == 1 && Path.GetFileName(Encoding.UTF8.GetString(packet, 6, packet.Length - 6)) == "_DBreezeTranJrnl")
                Interlocked.Increment(ref Opens);
            return handler.ParseProtocol(packet);
        }
    }

    internal static void ShareRemoteJournal(string testRoot)
    {
        string name = "journal-" + Guid.NewGuid().ToString("N");
        string root = Directory.CreateDirectory(Path.Combine(testRoot, name)).FullName;
        using (var server = new RemoteTablesHandler(root))
        {
            var link = new Link(server);
            DBreezeConfiguration Config() => new()
            {
                Storage = DBreezeConfiguration.eStorage.RemoteInstance,
                DBreezeDataFolderName = name,
                RICommunicator = link
            };
            var config = Config();
            using (var db = new DBreezeRemoteEngine(config))
            {
                using (db.GetTransaction()) { }
                int initial = link.Opens;
                using var first = new TransactionsJournal(db);
                using var second = new TransactionsJournal(db);
                if (first.GetTransactionNumber() != 1 || second.GetTransactionNumber() != 1)
                    throw new Exception("Journal numbers must remain independent.");

                int completed = 0;
                second.AddTableForTransaction(1, new Participant("b", () => completed++));
                first.AddTableForTransaction(1, new Participant("a", () =>
                {
                    second.FinishTransaction(1);
                    second.Dispose();
                    using var tx = db.GetTransaction();
                    tx.SynchronizeTables("a", "b");
                    tx.Insert("a", 1, 22);
                    tx.Insert("b", 1, 23);
                    tx.Commit();
                    completed++;
                }));
                first.FinishTransaction(1);
                first.Dispose();
                if (completed != 2 || link.Opens != initial || !db.DBisOperable)
                    throw new Exception("A standalone journal changed the engine's active journal.");

                var other = new Link(server);
                config.RICommunicator = other;
                Expect<InvalidOperationException>(() => new TransactionsJournal(db).Dispose());
                config.RICommunicator = link;
                if (other.Opens != 0)
                    throw new Exception("An unbound transport opened a journal.");
                using var update = db.GetTransaction();
                update.SynchronizeTables("a", "b");
                update.Insert("a", 2, 32);
                update.Insert("b", 2, 33);
                update.Commit();

                // A custom callback can have a name that has never been a table.
                // Neither a callback-only decision nor a mixed one can leave an
                // unresolved name in the engine's durable journal.
                using var custom = new TransactionsJournal(db);
                int calls = 0;
                foreach (ulong group in new ulong[] { 10, 11 })
                {
                    if (group == 11)
                        custom.AddTableForTransaction(group, new Participant("a", () => calls++));
                    custom.AddTableForTransaction(group, new Participant("callback", () =>
                    {
                        calls++;
                        throw new IOException("test");
                    }));
                    Expect<IOException>(() => custom.FinishTransaction(group));
                    Expect<InvalidOperationException>(() => custom.RemoveTransactionFromDictionary(group));
                }
                if (calls != 3 || db.Scheme.IfUserTableExists("callback"))
                    throw new Exception("A callback was skipped or registered as a table.");
            }

            using var next = new DBreezeRemoteEngine(Config());
            using var read = next.GetTransaction();
            if (read.Select<int, int>("a", 1).Value != 22 || read.Select<int, int>("b", 1).Value != 23 ||
                read.Select<int, int>("a", 2).Value != 32 || read.Select<int, int>("b", 2).Value != 33)
                throw new Exception("A two-table commit was not preserved.");
        }
        Directory.Delete(root, recursive: true);
    }
}
