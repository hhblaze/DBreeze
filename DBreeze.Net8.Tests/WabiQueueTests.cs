using System.Reflection;
using DBreeze;
using DBreeze.LianaTrie;
using DBreeze.Storage.RemoteInstance;
using Mode = DBreeze.DBreezeConfiguration.eStorage;

internal static class WabiQueueTests
{
    private sealed class Local(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] request) => handler.ParseProtocol(request);
    }

    private static FieldInfo Member(object o, string name) =>
        o.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static void Check(bool ok, string step)
    {
        if (!ok) throw new Exception("WABI queue: " + step);
    }

    private static void Drain(DBreezeEngine db)
    {
        var indexer = Member(db, "DeferredIndexer").GetValue(db)!;
        var gate = Member(indexer, "_sync").GetValue(indexer)!;
        var rows = (LTrie)Member(indexer, "_lTrie").GetValue(indexer)!;
        var running = Member(indexer, "_workerRunning");
        Check(SpinWait.SpinUntil(() =>
        {
            lock (gate) return !(bool)running.GetValue(indexer)! && rows.Count(true) == 0;
        }, TimeSpan.FromSeconds(30)), "worker stopped with pending rows");
    }

    internal static void Run(string root)
    {
        var hook = typeof(DBreezeEngine).Assembly.GetType("DBreeze.Storage.DurabilityTestHooks")
            ?.GetField("Handler", BindingFlags.Static | BindingFlags.NonPublic);
        if (hook != null)
        {
            foreach (string point in new[] { "wabi.queue-prepared", "journal.committed",
                "journal.participant-finalized", "journal.text-queue-finalized" })
                Interrupted(root, hook, point);
        }
        foreach (var mode in new[] { Mode.MEMORY, Mode.DISK, Mode.RemoteInstance })
        {
            string path = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
            bool remote = mode == Mode.RemoteInstance;
            using var server = remote ? new RemoteTablesHandler(Path.Combine(path, "server")) : null;
            DBreezeEngine Open()
            {
                var config = new DBreezeConfiguration
                {
                    Storage = mode, DBreezeDataFolderName = remote ? "db" : path,
                    RICommunicator = remote ? new Local(server!) : null
                };
                if (mode == Mode.DISK) config.AlternativeTablesLocations.Add("docs", Path.Combine(path, "alt"));
                return remote ? new DBreezeRemoteEngine(config) : new DBreezeEngine(config);
            }

            using (var db = Open())
            {
                if (remote) { using var startup = db.GetTransaction(); }
                var indexer = Member(db, "DeferredIndexer").GetValue(db)!;
                var seq = Member(indexer, "_sequence");
                using (var tx = db.GetTransaction())
                {
                    tx.SynchronizeTables("docs", "DBreeze.TextIndexer");
                    tx.TextInsert("docs", [1], "", "red");
                    tx.Insert("DBreeze.TextIndexer", 1, 1);
                    tx.Commit();

                    // Admission failure after preparing the tables must leave both old values intact.
                    var saved = seq.GetValue(indexer);
                    seq.SetValue(indexer, long.MaxValue);
                    try
                    {
                        tx.TextInsert("docs", [1], "", "blue", true);
                        tx.Insert("DBreeze.TextIndexer", 1, 2);
                        tx.Commit();
                        throw new Exception("Queue exhaustion was ignored");
                    }
                    catch (InvalidOperationException ex) when (ex.Message.Contains("sequence")) { }
                    finally { seq.SetValue(indexer, saved); }
                    tx.Commit();
                    Check(tx.Select<int,int>("DBreeze.TextIndexer", 1).Value == 1, "rolled back peer");
                    Check(tx.TextSearch("docs").BlockOr("", "red").GetDocumentIDs().Count() == 1, "rolled back text");
                    tx.TextInsert("docs", [1], "", "green", true);
                    tx.Insert("DBreeze.TextIndexer", 1, 3);
                    tx.Commit();
                    tx.Commit();
                }
                Drain(db);
                Verify(db);
                if (mode == Mode.MEMORY)
                {
                    Parallel.For(0, 4, thread =>
                    {
                        for (int i = 0; i < 32; i++)
                        {
                            using var tx = db.GetTransaction();
                            tx.TextInsert("writer" + thread, [(byte)i], "", "green", true);
                            tx.Commit();
                        }
                    });
                    Drain(db);
                    using var read = db.GetTransaction();
                    for (int i = 0; i < 4; i++)
                        Check(read.TextSearch("writer" + i).BlockOr("", "green").GetDocumentIDs().Count() == 32, "writer");
                }
            }
            if (mode != Mode.MEMORY)
            {
                using var reopened = Open();
                Verify(reopened);
            }
        }
    }

    private static void Interrupted(string root, FieldInfo hook, string point)
    {
        string path = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
        using (var db = new DBreezeEngine(path))
        using (var tx = db.GetTransaction())
        {
            tx.TextInsert("docs", [1], "", "red");
            tx.Commit();
            tx.TextInsert("docs", [1], "", "green", true);
            int thread = Environment.CurrentManagedThreadId;
            var saved = hook.GetValue(null);
            bool prepared = false;
            int finalized = 0;
            bool queuePublished = false;
            try
            {
                hook.SetValue(null, (Action<string>)(step =>
                {
                    if (thread != Environment.CurrentManagedThreadId) return;
                    if (step == "wabi.queue-prepared") prepared = true;
                    if (step == "journal.participant-finalized") finalized++;
                    if (step == "journal.text-queue-finalized") queuePublished = true;
                    if (point == step) throw new IOException("WABI interrupted at " + point);
                }));
                tx.Commit();
                throw new Exception("Checkpoint not reached: " + point);
            }
            catch (IOException e) when (e.Message == "WABI interrupted at " + point) { }
            finally { hook.SetValue(null, saved); }
            Check(prepared && (!queuePublished || finalized == 1), "publication order");
            Check(!queuePublished || point == "journal.text-queue-finalized", "early publication");
        }
        using var reopened = new DBreezeEngine(path);
        Drain(reopened);
        using var read = reopened.GetTransaction();
        bool before = point == "wabi.queue-prepared";
        Check(read.TextSearch("docs").BlockOr("", "red").GetDocumentIDs().Any() == before, "red after " + point);
        Check(read.TextSearch("docs").BlockOr("", "green").GetDocumentIDs().Any() != before, "green after " + point);
    }

    private static void Verify(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        Check(tx.Select<int,int>("DBreeze.TextIndexer", 1).Value == 3, "user table name collision");
        Check(tx.TextSearch("docs").BlockOr("", "green").GetDocumentIDs().Single().SequenceEqual(new byte[] { 1 }), "green");
        foreach (var word in new[] { "red", "blue" })
            Check(!tx.TextSearch("docs").BlockOr("", word).GetDocumentIDs().Any(), word);
    }
}
