using DBreeze;
using DBreeze.Exceptions;
using DBreeze.Storage.RemoteInstance;
using Mode = DBreeze.DBreezeConfiguration.eStorage;
using Settings = DBreeze.DBreezeResources.Settings;

internal static class ResourceCursorTests
{
    private sealed class Link(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] packet) => handler.ParseProtocol(packet);
    }

    internal static void Run(string testRoot)
    {
        foreach (var mode in new[] { Mode.MEMORY, Mode.DISK, Mode.RemoteInstance })
        {
            string root = Path.Combine(testRoot, "resources-" + Guid.NewGuid().ToString("N"));
            bool remote = mode == Mode.RemoteInstance;
            using var server = remote ? new RemoteTablesHandler(root) : null;
            using var config = new DBreezeConfiguration
            {
                Storage = mode, DBreezeDataFolderName = remote ? "db" : root,
                RICommunicator = remote ? new Link(server) : null
            };
            using DBreezeEngine engine = remote ? new DBreezeRemoteEngine(config) : new DBreezeEngine(config);
            if (remote)
            {
                using var start = ((DBreezeRemoteEngine)engine).GetTransaction();
            }

            var resources = engine.Resources;
            foreach (bool ascending in new[] { true, false })
            foreach (bool fast in new[] { true, false })
            {
                string prefix = $"items-{ascending}-{fast}-";
                TestCursor(resources, prefix, ascending, fast);
                TestResume(resources, prefix + "я", ascending, fast);
            }
            TestDecode(resources);
        }
    }

    private static void TestCursor(DBreezeResources resources, string prefix, bool ascending, bool fast)
    {
        var settings = new Settings { HoldInMemory = false, FastUpdates = fast, SortingAscending = ascending };
        var memory = new Settings { HoldOnDisk = false };
        resources.Insert(prefix, 0, settings);
        resources.Insert(prefix + "b", 2, settings);
        resources.Insert(prefix + "c", 3, settings);
        resources.Insert(prefix + "d", 4, settings);
        resources.Insert(prefix + "e", 5, settings);
        resources.Insert(prefix + "f", 6, settings);
        resources.Insert(prefix + "g", 7, settings);
        resources.Insert(prefix + "m", 8, memory);
        resources.Insert("z", 500);
        resources.Insert("a", 600);
        string second = prefix + (ascending ? "b" : "f");
        string third = prefix + (ascending ? "c" : "e");
        string fifth = prefix + (ascending ? "e" : "c");
        resources.Insert(second, 202, memory);
        using var rows = resources.SelectStartsWith<int>(prefix, settings).GetEnumerator();
        Expect(ascending ? prefix : prefix + "g", ascending ? 0 : 7);

        resources.Insert("unrelated", prefix);
        Expect(second, 202);
        resources.Insert(third, 203, settings);
        Expect(third, 203);
        resources.Remove(prefix + "d");
        string added = prefix + (ascending ? "da" : "ca");
        resources.Insert(added, 300, settings);
        Expect(added, 300);
        resources.Insert(fifth, 205, memory);
        Expect(fifth, 205);
        resources.Remove(fifth);
        Expect(prefix + (ascending ? "f" : "b"), ascending ? 6 : 2);
        Expect(ascending ? prefix + "g" : prefix, ascending ? 7 : 0);
        if (rows.MoveNext()) throw new Exception("Prefix traversal crossed its bound.");
        if (resources.Select<int>(second) != 202 || resources.Select<int>(third) != 203 ||
            resources.Select<int>(prefix + "d") != 0 || resources.Select<int>(prefix + "m") != 8)
            throw new Exception("Traversal changed the resource cache.");

        void Expect(string key, int value)
        {
            if (!rows.MoveNext()) throw new Exception("Missing resource " + key);
            if (rows.Current.Key != key || rows.Current.Value != value)
                throw new Exception($"Expected {key}={value}, got {rows.Current}.");
        }
    }

    private static void TestResume(DBreezeResources resources, string prefix, bool ascending, bool fast)
    {
        var settings = new Settings { SortingAscending = ascending, FastUpdates = fast };
        var persisted = new Settings { HoldInMemory = false, FastUpdates = fast };
        string first = prefix + (ascending ? "1" : "3");
        string added = prefix + (ascending ? "21" : "19");
        string last = prefix + (ascending ? "3" : "1");
        resources.Insert(new Dictionary<string, int>
        {
            [first] = 1, [prefix + "2"] = 2, [last] = 3
        }, persisted);
        using var rows = resources.SelectStartsWith<int>(prefix, settings).GetEnumerator();
        if (!rows.MoveNext() || rows.Current.Key != first)
            throw new Exception("Unexpected initial key.");

        settings.SortingAscending = !ascending;
        resources.Remove(new[] { first, prefix + "2" });
        resources.Insert(new Dictionary<string, int>
        {
            [prefix + (ascending ? "0" : "4")] = 0, [added] = 21
        }, persisted);
        if (!rows.MoveNext() || rows.Current.Key != added || rows.Current.Value != 21)
            throw new Exception("Resuming after a batch changed order or exposed a removed key.");

        resources.Insert(last, 33, persisted);
        if (!rows.MoveNext() || rows.Current.Key != last || rows.Current.Value != 33 || rows.MoveNext())
            throw new Exception("Prefix traversal did not return the updated final row.");
        if (resources.Select<int>(last) != 33 || resources.Select<int>(prefix + "2") != 0)
            throw new Exception("A stale entry reached the resource cache.");
    }

    private static void TestDecode(DBreezeResources resources)
    {
        var uncached = new Settings { HoldInMemory = false };
        foreach (string op in new[] { "point", "batch", "prefix" })
        {
            string key = "type-" + op;
            resources.Insert(key, new byte[] { 1 }, uncached);
            for (int pass = 0; pass < 2; pass++)
            {
                try
                {
                    if (op == "point") resources.Select<int>(key);
                    else if (op == "batch") resources.Select<int>(new[] { key });
                    else resources.SelectStartsWith<int>(key).Single();
                    throw new Exception("Unexpected conversion result.");
                }
                catch (DBreezeException error) when (error.InnerException is IndexOutOfRangeException) { }
            }
            if (!resources.Select<byte[]>(key).SequenceEqual(new byte[] { 1 }))
                throw new Exception("A conversion failure changed the stored value.");
        }
    }
}