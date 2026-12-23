using DBreeze;
using DBreeze.Exceptions;
using DBreeze.LianaTrie;
using DBreeze.Storage;
using DBreeze.Storage.RemoteInstance;
using DBreeze.Transactions;
using System.Text;

internal static class RemoteBindingTests
{
    private sealed class Link(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        internal Action AfterSchema, AfterFirstParticipant;
        internal int StrictOpens;
        internal int Calls;
        public byte[] Send(byte[] packet)
        {
            Interlocked.Increment(ref Calls);
            byte[] reply = handler.ParseProtocol(packet);
            if (packet[1] == 1 && AfterSchema != null &&
                Path.GetFileName(Encoding.UTF8.GetString(packet, 6, packet.Length - 6)) == "_DBreezeSchema")
                Interlocked.Exchange(ref AfterSchema, null)?.Invoke();
            if (packet[1] == 14 && ++StrictOpens == 1)
                Interlocked.Exchange(ref AfterFirstParticipant, null)?.Invoke();
            return reply;
        }
    }

    private static DBreezeConfiguration Config(Link link) => new()
    {
        Storage = DBreezeConfiguration.eStorage.RemoteInstance,
        DBreezeDataFolderName = "db",
        RICommunicator = link
    };

    private static void Seed(Link link, int start)
    {
        using var db = new DBreezeRemoteEngine(Config(link));
        foreach (var name in new[] { "a", "b" })
        {
            using var tx = db.GetTransaction();
            tx.Insert(name, 1, ++start);
            tx.Commit();
        }
    }

    private static void Check(Link link, int a, int b)
    {
        using var db = new DBreezeRemoteEngine(Config(link));
        using var tx = db.GetTransaction();
        if (tx.Select<int, int>("a", 1).Value != a || tx.Select<int, int>("b", 1).Value != b)
            throw new Exception("Commit crossed server roots.");
    }

    private static void Reject(Func<Transaction> open)
    {
        try
        {
            using var tx = open();
            throw new Exception("Transaction accepted a changed remote transport.");
        }
        catch (DBreezeException ex) when (ex.InnerException is InvalidOperationException error &&
            error.Message.Contains("RICommunicator", StringComparison.Ordinal)) { }
    }

    internal static void Run(string testRoot)
    {
        string root = Path.Combine(testRoot, "binding-" + Guid.NewGuid().ToString("N"));
        using (var first = new RemoteTablesHandler(Path.Combine(root, "first")))
        using (var second = new RemoteTablesHandler(Path.Combine(root, "second")))
        {
            var a = new Link(first);
            var b = new Link(second);
            Seed(a, 10);
            Seed(b, 20);
            int before = b.Calls;
            var config = Config(b);
            using (var db = new DBreezeRemoteEngine(config))
            {
                // Transport selection stays lazy until the engine actually opens the schema.
                config.RICommunicator = a;
                using (var tx = db.GetTransaction())
                {
                    tx.SynchronizeTables("a", "b");
                    tx.Insert("a", 1, 101);
                    config.RICommunicator = b;
                    tx.Insert("b", 1, 102);
                    tx.Commit();
                }
                if (b.Calls != before)
                    throw new Exception("Second table used a different transport.");
                DBreezeEngine owner = db;
                Reject(db.GetTransaction);
                Reject(owner.GetTransaction);
                Reject(() => db.GetTransaction(eTransactionTablesLockTypes.EXCLUSIVE, "a"));
                config.RICommunicator = null;
                Reject(() => owner.GetTransaction(eTransactionTablesLockTypes.SHARED, "b"));
                config.RICommunicator = a;
                using var read = db.GetTransaction();
                if (read.Select<int, int>("b", 1).Value != 102 || !db.DBisOperable)
                    throw new Exception("The original transport could not resume.");
            }

            // Changing the field between opening the schema and the journal must
            // neither move system files nor publish an unusable transaction.
            var changed = Config(a);
            a.AfterSchema = () => changed.RICommunicator = b;
            using (var db = new DBreezeRemoteEngine(changed))
            {
                Reject(db.GetTransaction);
                changed.RICommunicator = a;
                using var tx = db.GetTransaction();
                if (tx.Select<int, int>("a", 1).Value != 101)
                    throw new Exception("Failed to reuse the initialized schema.");
            }
            if (b.Calls != before)
                throw new Exception("Unexpected request to a second server.");
            Check(a, 101, 102);
            Check(b, 21, 22);

            // Replay a two-table decision, switching after the first real open.
            string folder = Path.Combine(root, "first", "db");
            string journal = Path.Combine(folder, "_DBreezeTranJrnl");
            using (var options = new DBreezeConfiguration { DBreezeDataFolderName = folder })
            using (var tree = new LTrie(new StorageLayer(journal, new TrieSettings(), options)))
            {
                byte[] key = new byte[8];
                key[7] = 1;
                byte[] names = Encoding.UTF8.GetBytes("<ArrayOfString><string>a</string><string>b</string></ArrayOfString>");
                tree.Add(ref key, ref names);
                tree.Commit();
            }

            var recovering = Config(a);
            before = b.Calls;
            a.AfterFirstParticipant = () => recovering.RICommunicator = b;
            using (var db = new DBreezeRemoteEngine(recovering))
                Reject(db.GetTransaction);
            if (a.StrictOpens != 2 || b.Calls != before)
                throw new Exception("Recovery did not stay on the original transport.");
            Check(a, 101, 102);
            Check(b, 21, 22);
        }
        Directory.Delete(root, true);
    }
}
