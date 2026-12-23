using System.Globalization;
using DBreeze;
using DBreeze.Storage.RemoteInstance;
using DBreeze.Transactions;
using Node = DBreeze.DataStructures.DataAsTree;
using Mode = DBreeze.DBreezeConfiguration.eStorage;

internal static class DataAsTreeTests
{
    private sealed class Loopback(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] request) => handler.ParseProtocol(request);
    }

    private static void Check(bool condition, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!condition)
            throw new InvalidOperationException($"DataAsTree check failed at line {line}");
    }

    private static void Reject(Action operation, string message)
    {
        try { operation(); }
        catch (Exception ex) when (ex.Message == message) { return; }
        throw new InvalidOperationException($"Expected {message}");
    }

    internal static void Run(string testRoot)
    {
        foreach (var storage in Enum.GetValues<Mode>())
        foreach (bool fast in new[] { false, true })
        {
            string path = Directory.CreateDirectory(Path.Combine(testRoot, $"tree-{storage}-{fast}-{Guid.NewGuid():N}")).FullName;
            bool remote = storage == Mode.RemoteInstance;
            using var server = remote ? new RemoteTablesHandler(Path.Combine(path, "server")) : null;
            using var config = new DBreezeConfiguration
            {
                Storage = storage,
                DBreezeDataFolderName = remote ? "db" : path,
                RICommunicator = remote ? new Loopback(server) : null
            };
            using DBreezeEngine db = remote ? new DBreezeRemoteEngine(config) : new DBreezeEngine(config);
            Children(db, fast);
            Prefix(db, fast);
            InterleavedSource(db, fast);
            Ids(db, fast);
            Content(db, fast);
            if (storage == Mode.MEMORY)
                NameIndex(db, fast);
        }
    }

    private static long Counter(Transaction tx, string table) => tx.Select<byte, long>(table, 1).Value;

    private static void Children(DBreezeEngine db, bool fast)
    {
        const string table = "children";
        string full = new('я', 128);
        using (var tx = db.GetTransaction())
        {
            tx.SynchronizeTables(table);
            var root = new Node(table, tx, fast);
            Check(!root.GetChildren().Any() && !root.GetNodesByName("a").Any());
            var a = root.AddNode(new Node("Alpha", [1]));
            var b = a.AddNode(new Node("Beta", [2]));
            a.AddNodes([new Node("Beta", [3]), new Node(full)]);
            Check(a.GetContent().SequenceEqual(new byte[] { 1 }));
            Check(b.GetContent().SequenceEqual(new byte[] { 2 }));
            Check(b.ParentNodeId == 1 && b.NodeId == 2);
            Check(root.GetChildren().Single().NodeId == 1);
            Check(root.GetNodesByName("beta").Select(n => n.NodeId).SequenceEqual(new long[] { 2, 3 }));
            Check(root.GetFirstLevelChildrenNodesByParentId(1).Select(n => n.NodeId).SequenceEqual(new long[] { 2, 3, 4 }));
            Check(root.GetNodeByParentIdAndNodeId(1, 4).NodeName == full);
            tx.Commit();
        }
        using (var tx = db.GetTransaction())
        {
            tx.SynchronizeTables(table);
            var root = new Node(table, tx, fast);
            var a = root.GetChildren().Single();
            Check(a.GetChildren().Select(n => n.NodeName).SequenceEqual(new[] { "Beta", "Beta", full }));
            Check(root.GetFirstLevelChildrenNodesByParentId(1).Last().NodeName == full);
            Check(Counter(tx, table) == 4);
            var b = root.GetNodesByName("beta").First();
            b.NodeName = "new";
            b.NodeContent = [4];
            a.AddNode(b);
            Check(root.GetNodesByName("beta").Single().NodeId == 3);
            Check(root.GetNodesByName("new").Single().NodeId == 2);
            a.RemoveNode(1, 3);
            a.RemoveNode(1, 4);
            Check(!root.GetNodesByName("b").Any() && !root.GetNodesByName(full).Any());
            Check(root.GetFirstLevelChildrenNodesByParentId(1).Single().NodeId == 2);
            tx.Commit();
        }
    }

    private static void Prefix(DBreezeEngine db, bool fast)
    {
        const string table = "prefix";
        using (var tx = db.GetTransaction())
        {
            tx.SynchronizeTables(table, "other");
            tx.Insert("other", 1, 7);
            var root = new Node(table, tx, fast);
            int passes = 0;
            IEnumerable<Node> Once()
            {
                if (++passes != 1) throw new InvalidOperationException("Repeated enumeration");
                yield return new Node("first");
                yield return new Node("second");
            }
            root.AddNodes(Once());
            Check(passes == 1 && Counter(tx, table) == 2);
            Reject(() => root.AddNodes([]), "Nodes are not supplied");
            Reject(() => root.AddNodes([new Node("valid"), null]), "Node can't be empty");
            Check(Counter(tx, table) == 3);
            var broken = new Node("bad", [42]) { NodeName = "" };
            Reject(() => root.AddNodes([new Node("before"), broken]), "Node name can't be empty");
            Check(broken.NodeId == 0 && Counter(tx, table) == 4);
            IEnumerable<Node> Failing()
            {
                yield return new Node("fifth");
                throw new FormatException("item");
            }
            Reject(() => root.AddNodes(Failing()), "item");
            Check(Counter(tx, table) == 5);
            tx.Commit();
        }
        using (var tx = db.GetTransaction())
        {
            tx.SynchronizeTables(table);
            Check(tx.Select<int, int>("other", 1).Value == 7);
            var root = new Node(table, tx, fast);
            Check(root.AddNode(new Node("next")).NodeId == 6);
            Check(root.GetChildren().Select(n => n.NodeName).SequenceEqual(new[] { "first", "second", "valid", "before", "fifth", "next" }));
            Check(root.GetNodesByName("fifth").Single().NodeId == 5);
            tx.Commit();
            Reject(() => root.AddNodes([new Node("discard"), null]), "Node can't be empty");
            tx.Rollback();
        }
        using (var tx = db.GetTransaction())
        {
            tx.SynchronizeTables(table);
            var root = new Node(table, tx, fast);
            Check(Counter(tx, table) == 6 && !root.GetNodesByName("discard").Any());
            Check(root.AddNode(new Node("again")).NodeId == 7);
            tx.Commit();
        }
    }

    private static void InterleavedSource(DBreezeEngine db, bool fast)
    {
        const string table = "interleaved";
        using var tx = db.GetTransaction();
        tx.SynchronizeTables(table);
        var root = new Node(table, tx, fast);
        IEnumerable<Node> Generate()
        {
            yield return new Node("first");
            Check(Counter(tx, table) == 1);
            var secondRoot = new Node(table, tx, fast);
            secondRoot.AddNode(new Node("manual") { NodeId = 90 });
            yield return new Node("last");
        }
        root.AddNodes(Generate());
        Check(Counter(tx, table) == 91);
        tx.Commit();
        Check(new Node(table, tx, fast).GetChildren().Select(n => n.NodeId).SequenceEqual(new long[] { 1, 90, 91 }));
    }

    private static void Ids(DBreezeEngine db, bool fast)
    {
        const string table = "ids";
        using var tx = db.GetTransaction();
        tx.SynchronizeTables(table);
        var root = new Node(table, tx, fast);
        root.AddNode(new Node("manual") { NodeId = 8 });
        Check(root.AddNode(new Node("auto")).NodeId == 9);
        root.AddNodes(new List<Node> { new("ten") { NodeId = 10 }, new("eleven") });
        Check(Counter(tx, table) == 11);
        tx.Insert<byte, long>(table, 1, 7); // Legacy table with a counter behind four occupied keys.
        tx.Commit();
        root = new Node(table, tx, fast);
        Check(root.AddNode(new Node("twelve")).NodeId == 12);
        Check(root.GetNodesByName("manual").Single().NodeName == "manual");
        Check(root.GetChildren().Count() == 5);
        var last = new Node("last") { NodeId = long.MaxValue };
        bool overflow = false;
        try { root.AddNodes([last, new Node("overflow")]); }
        catch (OverflowException) { overflow = true; }
        Check(overflow && Counter(tx, table) == long.MaxValue);
        Check(root.GetFirstLevelChildrenNodesByParentId(0).Last().NodeId == long.MaxValue);
        tx.Rollback();
    }

    private static void NameIndex(DBreezeEngine db, bool fast)
    {
        var saved = CultureInfo.CurrentCulture;
        try
        {
            foreach (string from in new[] { "tr-TR", "en-US" })
            foreach (string to in new[] { "tr-TR", "en-US" })
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(from);
                string table = "names-" + from + "-" + to;
                using var tx = db.GetTransaction();
                tx.SynchronizeTables(table);
                var root = new Node(table, tx, fast);
                root.AddNodes([new Node("Istanbul"), new Node("istanbul"), new Node("Izmir")]);
                tx.Commit();

                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(to);
                root = new Node(table, tx, fast);
                var item = root.GetNodeByParentIdAndNodeId(0, 1);
                item.NodeName = "istanbul";
                if (fast) root.AddNodes([item]);
                else root.AddNode(item);
                root.RemoveNode(0, 3);
                tx.Commit();

                root = new Node(table, tx, fast);
                Check(!root.GetNodesByName("ı").Any());
                Check(!root.GetNodesByName("iz").Any());
                long[] ids = root.GetNodesByName("istanbul").Select(n => n.NodeId).ToArray();
                Check(ids.SequenceEqual(from == "tr-TR" ? new long[] { 2, 1 } : new long[] { 1, 2 }));
                Check(tx.SelectTable(table, (byte)3, 0).Count() == 1);
            }
        }
        finally { CultureInfo.CurrentCulture = saved; }
    }

    private static void Content(DBreezeEngine db, bool fast)
    {
        const string table = "content";
        using var tx = db.GetTransaction();
        tx.SynchronizeTables(table);
        var root = new Node(table, tx, fast);
        root.AddNode(new Node("name", [10, 20, 30]));
        tx.Commit();
        root = new Node(table, tx, fast);
        var old = root.GetChildren().Single();
        var current = root.GetChildren().Single();
        current.NodeContent = [50, 60];
        root.AddNode(current);
        Check(old.GetContent().SequenceEqual(new byte[] { 10, 20, 30 }));
        Check(current.GetContent().SequenceEqual(new byte[] { 50, 60 }));
        current.NodeName = "";
        current.NodeContent = [80, 90];
        Reject(() => root.AddNode(current), "Node name can't be empty");
        Check(root.GetNodesByName("name").Single().GetContent().SequenceEqual(new byte[] { 50, 60 }));
        tx.Commit();
        root = new Node(table, tx, fast);
        var saved = root.GetChildren().Single();
        Check(saved.GetContent().SequenceEqual(new byte[] { 50, 60 }));
        saved.NodeContent = [];
        root.AddNode(saved);
        Check(root.GetChildren().Single().GetContent().Length == 0);
        tx.Rollback();
        Check(new Node(table, tx, fast).GetChildren().Single().GetContent().Length == 2);
    }
}
