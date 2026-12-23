using System.Collections;
using System.Reflection;
using DBreeze;
using DBreeze.DataTypes;
using DBreeze.Transactions;

internal static class WriterHandoffTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

    public static void Run(string root)
    {
        foreach (bool disk in new[] { false, true })
        foreach (bool nested in new[] { false, true })
        {
            Check(root, disk, nested, alreadyWaiting: false);
            Check(root, disk, nested, alreadyWaiting: true);
        }
        // A's first tree has completed its rollback while its second one is paused.
        foreach (bool disk in new[] { false, true })
            Check(root, disk, nested: false, alreadyWaiting: false, pauseSecond: true);
        Check(root, disk: false, nested: false, alreadyWaiting: false, failAfterFinish: true);
    }

    private static void Check(string root, bool disk, bool nested, bool alreadyWaiting,
        bool failAfterFinish = false, bool pauseSecond = false)
    {
        const string table = "handoff";
        const string second = "tail";
        string path = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        var config = new DBreezeConfiguration
        {
            Storage = disk ? DBreezeConfiguration.eStorage.DISK : DBreezeConfiguration.eStorage.MEMORY,
            DBreezeDataFolderName = path
        };

        void Insert(Transaction tx, int key)
        {
            if (nested)
                tx.InsertTable<byte>(table, 3, 0).Insert(key, key * 11);
            else
                tx.Insert(table, key, key * 11);
        }

        void Verify(DBreezeEngine db)
        {
            using var tx = db.GetTransaction();
            Row<int, int> Read(int key) => nested
                ? tx.SelectTable<byte>(table, 3, 0).Select<int, int>(key)
                : tx.Select<int, int>(table, key);
            if (pauseSecond && (tx.Select<int, int>(second, 1).Value != 11 || tx.Select<int, int>(second, 4).Exists))
                throw new Exception("The second table lost its commit or retained its draft.");
            if (Read(1).Value != 11 || Read(2).Value != 22 || Read(3).Exists || Read(4).Exists ||
                tx.Select<int, int>("unrelated", 1).Value != 1)
                throw new Exception($"Writer handoff lost a commit or retained a draft (disk={disk}, nested={nested}, alreadyWaiting={alreadyWaiting}).");
        }

        using (var db = new DBreezeEngine(config))
        using (var committed = new ManualResetEventSlim())
        using (var startDispose = new ManualResetEventSlim(!alreadyWaiting))
        using (var cleaning = new ManualResetEventSlim())
        using (var release = new ManualResetEventSlim())
        using (var inserted = new ManualResetEventSlim())
        {
            var owner = Worker(() =>
            {
                try
                {
                    using var tx = db.GetTransaction();
                    if (pauseSecond)
                        tx.SynchronizeTables(table, second);
                    Insert(tx, 1);
                    if (pauseSecond)
                        tx.Insert(second, 1, 11);
                    tx.Commit();
                    if (alreadyWaiting || pauseSecond)
                        Insert(tx, 4);
                    if (pauseSecond)
                        tx.Insert(second, 4, 44);
                    // Pause only the last callback, without taking any coordinator lock.
                    var unit = Field<object>(tx, "_transactionUnit");
                    var writes = Field<Dictionary<string, ITransactable>>(unit, "_transactionWriteTables");
                    string paused = pauseSecond ? second : table;
                    if (pauseSecond && !writes.Keys.SequenceEqual(new[] { table, second }))
                        throw new Exception("Expected to pause after the first table.");
                    writes[paused] = new PausedFinish(writes[paused], cleaning, release, failAfterFinish);
                    committed.Set();
                    Wait(startDispose);
                }
                catch (FinishException) when (failAfterFinish)
                {
                    return;
                }
                if (failAfterFinish)
                    throw new Exception("Dispose swallowed a cleanup error.");
            });

            bool acquiredEarly;
            Task successor;
            try
            {
                Wait(alreadyWaiting ? committed : cleaning);
                var coordinator = Field<object>(db, "_transactionsCoordinator");
                var sync = Field<object>(coordinator, "_sync_dl");
                var waiters = Field<IDictionary>(coordinator, "_writeWaiters");
                var id = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                successor = Worker(() =>
                {
                    using var tx = db.GetTransaction();
                    id.SetResult(tx.ManagedThreadId);
                    if (!alreadyWaiting)
                        tx.SynchronizeTables(nested ? "hand*" : table);
                    Insert(tx, 2);
                    inserted.Set();
                    owner.WaitAsync(Limit).GetAwaiter().GetResult();
                    tx.Commit();
                    Insert(tx, 3); // Dispose must still undo work after the last commit.
                });

                int thread = id.Task.WaitAsync(Limit).GetAwaiter().GetResult();
                bool QueuedOrInserted()
                {
                    if (!Monitor.TryEnter(sync))
                        return false;
                    try { return waiters.Contains(thread) || inserted.IsSet || successor.IsCompleted; }
                    finally { Monitor.Exit(sync); }
                }

                if (!SpinWait.SpinUntil(QueuedOrInserted, Limit))
                    throw new TimeoutException("Successor neither queued nor acquired the table.");

                startDispose.Set();
                Wait(cleaning);
                Worker(() =>
                {
                    using var tx = db.GetTransaction();
                    tx.Insert("unrelated", 1, 1);
                    tx.Commit();
                }).WaitAsync(Limit).GetAwaiter().GetResult();
                acquiredEarly = inserted.IsSet;
            }
            finally
            {
                startDispose.Set();
                release.Set();
            }

            Task.WhenAll(owner, successor).WaitAsync(Limit).GetAwaiter().GetResult();
            Verify(db);
            if (acquiredEarly)
                throw new Exception("A writer acquired the table before its predecessor finished.");
        }
        if (disk)
        {
            using var reopened = new DBreezeEngine(path);
            Verify(reopened);
        }
    }

    private static void Wait(ManualResetEventSlim gate)
    {
        if (!gate.Wait(Limit))
            throw new TimeoutException("Writer handoff stalled.");
    }

    private static Task Worker(Action action) => Task.Factory.StartNew(action,
        CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static T Field<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(instance);

    private sealed class FinishException : Exception { }

    private sealed class PausedFinish(ITransactable table, ManualResetEventSlim entered,
        ManualResetEventSlim release, bool failAfterFinish) : ITransactable
    {
        public void TransactionIsFinished(int thread)
        {
            entered.Set();
            Wait(release);
            table.TransactionIsFinished(thread);
            if (failAfterFinish)
                throw new FinishException();
        }

        public string TableName { get => table.TableName; set => table.TableName = value; }
        public void ModificationThreadId(int id) => table.ModificationThreadId(id);
        public void SingleCommit() => table.SingleCommit();
        public void SingleRollback() => table.SingleRollback();
        public void ITRCommit() => table.ITRCommit();
        public void ITRCommitFinished() => table.ITRCommitFinished();
        public void ITRRollBack() => table.ITRRollBack();
    }
}
