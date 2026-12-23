using System.Text;
using DBreeze;
using DBreeze.Deployment;
using DBreeze.Exceptions;
using DBreeze.LianaTrie;
using DBreeze.Storage;
using DBreeze.Storage.RemoteInstance;
using Mode = DBreeze.DBreezeConfiguration.eStorage;

internal static class TableNumberTests
{
    private sealed class Loopback(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] request) => handler.ParseProtocol(request);
    }

    private static void Check(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!ok) throw new Exception($"Table number mismatch at line {line}");
    }

    private static void Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}");
    }

    internal static void Run(string root)
    {
        var dir = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N")));
        foreach (var mode in new[] { Mode.MEMORY, Mode.DISK, Mode.RemoteInstance })
            foreach (bool masked in new[] { false, true })
                Registration(Path.Combine(dir.FullName, $"{mode}-{masked}"), mode, masked);
        Unopened(Path.Combine(dir.FullName, "unopened"));
        Invalid(Path.Combine(dir.FullName, "invalid"));
        ConcurrentRename();
        dir.Delete(recursive: true);
    }

    private static void Put(DBreezeEngine db, string name)
    {
        using var tx = db.GetTransaction();
        tx.Insert(name, 1, 11);
        tx.Commit();
    }

    private static void Missing(Scheme scheme, string name)
    {
        Check(!scheme.TryGetTableNumber(name, out ulong missing) && missing == 0);
        Check(!scheme.IfUserTableExists(name));
    }

    private static void Registration(string path, Mode mode, bool masked)
    {
        Directory.CreateDirectory(path);
        using var handler = mode == Mode.RemoteInstance ? new RemoteTablesHandler(path + "-server") : null;
        DBreezeEngine Open()
        {
            var config = new DBreezeConfiguration
            {
                Storage = mode, DBreezeDataFolderName = handler == null ? path : "db",
                RICommunicator = handler == null ? null : new Loopback(handler)
            };
            if (masked) config.AlternativeTablesLocations["*"] = "";
            return handler == null ? new DBreezeEngine(config) : new DBreezeRemoteEngine(config);
        }

        const string name = "заказы-甲";
        using (var db = Open())
        {
            var scheme = db.Scheme;
            Missing(scheme, name);
            Put(db, name);
            Check(scheme.TryGetTableNumber(name, out ulong first) && first == 10000001);
            string original = scheme.GetTablePathFromTableName(name);
            Check(masked ? original == "MEMORY" : Path.GetFileName(original) == first.ToString());
            Missing(scheme, "other");
            if (mode == Mode.DISK && !masked)
            {
                Put(db, "other");
                scheme.RenameTable(name, "other");
                Missing(scheme, name);
                Check(scheme.TryGetTableNumber("other", out ulong n) && n == first);
                scheme.RenameTable("other", name);
            }
            scheme.DeleteTable(name);
            Missing(scheme, name);
            Put(db, name);
            Check(scheme.TryGetTableNumber(name, out ulong next));
            Check(next == first + (mode == Mode.DISK && !masked ? 2UL : 1UL));
        }
        if (mode == Mode.RemoteInstance) return;
        using var reopened = Open();
        if (mode == Mode.MEMORY)
        {
            Missing(reopened.Scheme, name);
            Put(reopened, name);
            Check(reopened.Scheme.TryGetTableNumber(name, out ulong n) && n == 10000001);
            return;
        }
        Check(reopened.Scheme.TryGetTableNumber(name, out ulong saved) && saved == (masked ? 10000002UL : 10000003UL));
        using var tx = reopened.GetTransaction();
        Check(tx.Select<int, int>(name, 1).Exists == !masked);
    }

    private static void Unopened(string path)
    {
        string alt = path + "-alt", unrelated = path + "-other";
        DBreezeConfiguration Options(string dir)
        {
            var cfg = new DBreezeConfiguration { DBreezeDataFolderName = path };
            cfg.AlternativeTablesLocations["a"] = dir;
            return cfg;
        }
        using (var db = new DBreezeEngine(Options(alt))) Put(db, "a");
        string file = Path.Combine(alt, "10000001");
        var options = Options(unrelated);
        using var next = new DBreezeEngine(options);
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
        using (File.Open(file + ".rol", FileMode.Open, FileAccess.Read, FileShare.None))
        using (File.Open(file + ".rhp", FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Check(next.Scheme.TryGetTableNumber("a", out ulong n) && n == 10000001);
            Check(!Directory.Exists(unrelated));
            options.AlternativeTablesLocations["a"] = alt;
            Check(next.Scheme.GetTablePathFromTableName("a") == file);
            Check(next.Scheme.TryGetTableNumber("a", out n) && n == 10000001);
        }
        using var tx = next.GetTransaction();
        Check(tx.Select<int, int>("a", 1).Value == 11);
    }

    private static void Invalid(string path)
    {
        using (var db = new DBreezeEngine(path)) Put(db, "valid");
        using (var cfg = new DBreezeConfiguration { DBreezeDataFolderName = path })
        using (var tree = new LTrie(new StorageLayer(Path.Combine(path, "_DBreezeSchema"), new TrieSettings(), cfg)))
        {
            tree.Add("@utshort"u8.ToArray(), new byte[9]);
            tree.Add("@utunknown"u8.ToArray(), new byte[10]);
            tree.Commit();
        }
        Scheme scheme;
        using (var db = new DBreezeEngine(path))
        {
            scheme = db.Scheme;
            Expect<ArgumentNullException>(() => ((Scheme)null).TryGetTableNumber("valid", out _));
            Expect<ArgumentNullException>(() => scheme.TryGetTableNumber(null, out _));
            Expect<DBreezeException>(() => scheme.TryGetTableNumber("", out _));
            Expect<DBreezeException>(() => scheme.TryGetTableNumber("a*", out _));
            Expect<EncoderFallbackException>(() => scheme.TryGetTableNumber("\ud800", out _));
            Expect<DBreezeException>(() => scheme.TryGetTableNumber(new string('я', 32767), out _));
            Expect<InvalidDataException>(() => scheme.TryGetTableNumber("short", out _));
            Expect<DBreezeException>(() => scheme.TryGetTableNumber("unknown", out _));
            Check(scheme.TryGetTableNumber("valid", out ulong n) && n == 10000001);
        }
        Expect<ObjectDisposedException>(() => scheme.TryGetTableNumber("valid", out _));
    }

    private static void ConcurrentRename()
    {
        using var db = new DBreezeEngine(new DBreezeConfiguration { Storage = Mode.MEMORY });
        Put(db, "a");
        var scheme = db.Scheme;
        using var ready = new ManualResetEventSlim();
        var reader = Task.Run(() =>
        {
            ready.Set();
            for (int i = 0; i < 2048; i++)
            {
                bool found = scheme.TryGetTableNumber((i & 1) == 0 ? "a" : "b", out ulong n);
                Check(n == (found ? 10000001UL : 0UL));
            }
        });
        ready.Wait();
        for (int i = 0; i < 32; i++)
        {
            scheme.RenameTable("a", "b");
            scheme.RenameTable("b", "a");
        }
        reader.GetAwaiter().GetResult();
        Check(scheme.TryGetTableNumber("a", out ulong final) && final == 10000001);
    }
}
