using DBreeze;
using DBreeze.Exceptions;
using DBreeze.Storage;
using DBreeze.Storage.RemoteInstance;
using Mode = DBreeze.DBreezeConfiguration.eStorage;

internal static class ConfigurationLifetimeTests
{
    private static void Reject(Action change)
    {
        try { change(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Configuration change was accepted.");
    }

    private static void Write(DBreezeEngine db, string name, int value)
    {
        using var tx = db.GetTransaction();
        tx.Insert(name, 1, value);
        tx.Commit();
    }

    internal static void Run(string testRoot)
    {
        string home = Directory.CreateDirectory(Path.Combine(testRoot, "config-" + Guid.NewGuid().ToString("N"))).FullName;
        DiskAndMemory(home);
        SharedAndFailed(home);
        Lazy(home);
        Directory.Delete(home, recursive: true);
    }

    private static void DiskAndMemory(string home)
    {
        string dir = Path.Combine(home, "main"), other = Path.Combine(home, "other");
        var c = new DBreezeConfiguration { DBreezeDataFolderName = dir };
        using (var db = new DBreezeEngine(c))
        {
            c.Storage = Mode.DISK;
            c.DBreezeDataFolderName = new string(dir.ToCharArray());
            Reject(() => c.Storage = Mode.MEMORY);
            Reject(() => c.DBreezeDataFolderName = other);
            if (c.Storage != Mode.DISK || c.DBreezeDataFolderName != dir || Directory.Exists(other))
                throw new Exception("Startup binding changed before the first transaction.");
            Write(db, "disk", 11);
            c.AlternativeTablesLocations.Add("cache", "");
            Write(db, "cache", 17);
            Reject(() => c.Storage = Mode.RemoteInstance);
            Reject(() => c.DBreezeDataFolderName = null);
            Write(db, "next", 22);
        }

        using (var db = new DBreezeEngine(c))
        {
            using var tx = db.GetTransaction();
            if (!db.Scheme.IfUserTableExists("cache") ||
                db.Scheme.GetTablePathFromTableName("cache") != "MEMORY" || tx.Count("cache") != 0 ||
                tx.Select<int, int>("disk", 1).Value != 11 || tx.Select<int, int>("next", 1).Value != 22)
                throw new Exception("Wrong persistent or volatile data after reopen.");
        }

        c.AlternativeTablesLocations.Add("external", other);
        Reject(() => c.Storage = Mode.MEMORY);
        if (c.Storage != Mode.DISK || c.AlternativeTablesLocations["external"] != other || Directory.Exists(other))
            throw new Exception("The failed transition changed the rules or created a directory.");
        c.AlternativeTablesLocations.Remove("external");
        c.Storage = Mode.MEMORY;
        c.DBreezeDataFolderName = other;
        using (var db = new DBreezeEngine(c))
        {
            Reject(() => c.Storage = Mode.DISK);
            Write(db, "test", 42);
            if (Directory.Exists(other)) throw new Exception("Unexpected local table.");
        }
    }

    private static void SharedAndFailed(string home)
    {
        var c = new DBreezeConfiguration { Storage = Mode.MEMORY };
        using (var first = new DBreezeEngine(c))
        using (var second = new DBreezeEngine(c))
        {
            first.Dispose();
            first.Dispose();
            Reject(() => c.Storage = Mode.DISK);
            Write(second, "active", 9);
        }
        c.Storage = Mode.DISK;
        c.DBreezeDataFolderName = Path.Combine(home, "file");
        File.WriteAllText(c.DBreezeDataFolderName, "test");
        try
        {
            using var bad = new DBreezeEngine(c);
            throw new Exception("Expected a failed start.");
        }
        catch (DBreezeException) { }
        c.DBreezeDataFolderName = Path.Combine(home, "valid");
        using (var owner = new DBreezeEngine(c))
        {
            try
            {
                using var second = new DBreezeEngine(c);
                throw new Exception("Expected the schema to be in use.");
            }
            catch (DBreezeException) { }
            Reject(() => c.Storage = Mode.MEMORY);
            Write(owner, "still-active", 41);
        }
        c.DBreezeDataFolderName = Path.Combine(home, "backup-db");
        c.Backup = new Backup(Path.Combine(home, "incremental"));
        using (var owner = new DBreezeEngine(c))
        {
            Reject(() => { using var busy = new DBreezeEngine(c); });
            Write(owner, "backed-up", 1);
        }
        using var reopened = new DBreezeEngine(c);
        using var read = reopened.GetTransaction();
        if (read.Select<int, int>("backed-up", 1).Value != 1)
            throw new Exception("An active backup did not survive reuse.");
    }

    private sealed class Link(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        internal Action FirstOpen;
        internal Action OnClose;
        public byte[] Send(byte[] packet)
        {
            if (packet[1] == 1) Interlocked.Exchange(ref FirstOpen, null)?.Invoke();
            if (packet[1] == 2) OnClose?.Invoke();
            return handler.ParseProtocol(packet);
        }
    }

    private static void Lazy(string home)
    {
        using var server = new RemoteTablesHandler(Path.Combine(home, "server"));
        var link = new Link(server);
        var c = new DBreezeConfiguration();
        using (var unused = new DBreezeRemoteEngine(c)) { }
        using (var db = new DBreezeRemoteEngine(c))
        {
            c.Storage = Mode.RemoteInstance;
            c.DBreezeDataFolderName = "chosen";
            c.RICommunicator = link;
            int guarded = 0;
            void Check()
            {
                Reject(() => c.Storage = Mode.DISK);
                Reject(() => c.DBreezeDataFolderName = "different");
                ++guarded;
            }
            link.FirstOpen = Check;
            _ = db.Scheme;
            if (guarded != 1) throw new Exception("Not bound before the first storage open.");
            Write(db, "one", 1);
            link.OnClose = Check;
            db.Dispose();
            if (guarded < 2) throw new Exception("No remote close was observed.");
            link.OnClose = null;
        }
        c.RICommunicator = null;
        using var failed = new DBreezeRemoteEngine(c);
        try
        {
            using var tx = failed.GetTransaction();
            throw new Exception("A missing transport was accepted.");
        }
        catch (DBreezeException) { }
        c.Storage = Mode.MEMORY;
        using (var next = new DBreezeEngine(c))
        {
            failed.Dispose();
            Reject(() => c.Storage = Mode.DISK);
            Write(next, "reused", 1);
        }
        string alternative = Path.Combine(home, "lazy-alternative");
        c.AlternativeTablesLocations.Add("work", alternative);
        using (var lazyMemory = new DBreezeRemoteEngine(c))
            Reject(() => { _ = lazyMemory.Scheme; });
        if (Directory.Exists(alternative)) throw new Exception("Unexpected lazy MEMORY disk location.");
        c.Storage = Mode.DISK;
    }
}
