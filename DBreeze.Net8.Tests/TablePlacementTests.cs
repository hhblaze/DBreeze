using DBreeze;
using DBreeze.Storage.RemoteInstance;
using System.Diagnostics;
using Mode = DBreeze.DBreezeConfiguration.eStorage;

internal static class TablePlacementTests
{
    private sealed class Loopback(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] request) => handler.ParseProtocol(request);
    }

    // A remote name and a MEMORY table without a folder both use relative
    // names. Run in a private working directory without changing the runner's.
    internal static void Run(string testRoot)
    {
        var folder = Directory.CreateDirectory(Path.Combine(testRoot, "placement-" + Guid.NewGuid().ToString("N")));
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = folder.FullName,
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { typeof(TablePlacementTests).Assembly.Location, "--placement-child" }
        };
        using var child = Process.Start(start);
        if (!child.WaitForExit(60_000))
            throw new TimeoutException("Table placement test did not finish.");
        if (child.ExitCode != 0)
            throw new Exception("Table placement failed in " + folder.FullName);
        folder.Delete(recursive: true);
    }

    internal static void RunChild()
    {
        // Even manual invocation of the child creates its own isolated folder.
        string home = Directory.CreateDirectory(Guid.NewGuid().ToString("N")).FullName;
        Environment.CurrentDirectory = home;
        Check(Mode.MEMORY, "");
        Check(Mode.MEMORY, "memory");
        Check(Mode.RemoteInstance, "remote");
        Check(Mode.RemoteInstance, "remote-mask", memoryMask: true);
        Check(Mode.DISK, "disk-mask", memoryMask: true);
        Check(Mode.RemoteInstance, "remote-disk", diskMask: true);
        Check(Mode.DISK, "disk", diskMask: true);
        CheckRuleChange();
        RuleLifetime();
        DeleteAfterClose();
        BoundRestore();
        WorkingFolder();
        MixedWorkingFolder();
        RejectDiskInMemory();
    }

    private static void Check(Mode mode, string folder, bool memoryMask = false, bool diskMask = false)
    {
        Directory.CreateDirectory(Path.GetFullPath(folder.Length == 0 ? "." : folder));
        string external = Path.GetFullPath(folder + "-external");
        string server = Path.GetFullPath(folder + "-server");
        bool remote = mode == Mode.RemoteInstance;
        string[] names = { "10000001", "10000001.rol", "10000001.rhp" };
        foreach (string name in names)
            File.WriteAllText(Path.Combine(folder, name), name);

        void Unchanged()
        {
            foreach (string name in names)
                if (File.ReadAllText(Path.Combine(folder, name)) != name)
                    throw new Exception("Unexpected local file change in " + folder);
        }

        using (var handler = remote ? new RemoteTablesHandler(server) : null)
        {
            var config = new DBreezeConfiguration
            {
                Storage = mode, DBreezeDataFolderName = folder,
                RICommunicator = remote ? new Loopback(handler) : null
            };
            if (memoryMask || diskMask)
                config.AlternativeTablesLocations.Add("orders", memoryMask ? "" : external);
            using DBreezeEngine db = remote ? new DBreezeRemoteEngine(config) : new DBreezeEngine(config);
            using (var tx = db.GetTransaction())
            {
                tx.Insert("orders", 1, 11);
                Unchanged();
                tx.Commit();
            }

            string path = db.Scheme.GetTablePathFromTableName("orders");
            string expected = memoryMask ? "MEMORY" : Path.Combine(diskMask ? external : folder, names[0]);
            if (path != expected || (diskMask && !File.Exists(path)))
                throw new Exception("Unexpected table location " + path);
            Unchanged();

            using (var locked = File.Open(Path.Combine(folder, names[0]), FileMode.Open, FileAccess.Read, FileShare.None))
                db.Scheme.DeleteTable("orders");
            db.Scheme.DeleteTable("orders");
            if (db.Scheme.IfUserTableExists("orders") ||
                (diskMask && names.Any(name => File.Exists(Path.Combine(external, name)))))
                throw new Exception("DeleteTable did not release its own table.");
        }
        Unchanged();
        if (remote && !diskMask && !memoryMask && names.Any(name => !File.Exists(Path.Combine(server, folder, name))))
            throw new Exception("Schema deletion changed remote file retention.");
    }

    private static void CheckRuleChange()
    {
        // A live in-memory object cannot own a newly configured local file.
        using var config = new DBreezeConfiguration { Storage = Mode.MEMORY };
        using var db = new DBreezeEngine(config);
        using (var tx = db.GetTransaction())
        {
            tx.Insert("cache", 1, 11);
            tx.Commit();
        }
        string external = Directory.CreateDirectory("new-rule").FullName;
        string path = Path.Combine(external, "10000001");
        File.WriteAllText(path, "unrelated");
        config.AlternativeTablesLocations.Add("cache", external);
        db.Scheme.DeleteTable("cache");
        if (File.ReadAllText(path) != "unrelated")
            throw new Exception("A new rule redirected deletion for an existing MEMORY object.");
    }

    private static void Put(DBreezeEngine db, string name, int key, int value)
    {
        using var tx = db.GetTransaction();
        tx.Insert(name, key, value);
        tx.Commit();
    }

    private static void RequireValue(DBreezeEngine db, string name, int key, int value)
    {
        using var tx = db.GetTransaction();
        var row = tx.Select<int, int>(name, key);
        if (!row.Exists || row.Value != value)
            throw new Exception($"Missing {name} row {key} with value {value}.");
    }

    private static void WaitForClose(string path)
    {
        if (!SpinWait.SpinUntil(() =>
        {
            try
            {
                using var handle = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
                return true;
            }
            catch (IOException) { return false; }
        }, TimeSpan.FromSeconds(10)))
            throw new Exception("Idle file did not close: " + path);
    }

    private static void RuleLifetime()
    {
        string main = Path.GetFullPath("original"), other = Path.GetFullPath("relocated");
        var config = new DBreezeConfiguration { DBreezeDataFolderName = main };
        string file;
        using (var db = new DBreezeEngine(config))
        {
            Put(db, "data-a", 1, 111);
            file = db.Scheme.GetTablePathFromTableName("data-a");
            config.AlternativeTablesLocations.Add("data-*", other);
            if (db.Scheme.GetTablePathFromTableName("data-a") != file)
                throw new Exception("A live mask redirected the reported location.");

            Put(db, "data-b", 1, 333);
            string second = db.Scheme.GetTablePathFromTableName("data-b");
            if (Path.GetDirectoryName(second) != other)
                throw new Exception("The first open of a new table ignored the rule.");
            WaitForClose(file);
            WaitForClose(second);
            config.AlternativeTablesLocations = new() { ["data-*"] = "" };
            RequireValue(db, "data-a", 1, 111);
            RequireValue(db, "data-b", 1, 333);
            Put(db, "data-a", 2, 222);
            Put(db, "data-c", 1, 444);
            config.AlternativeTablesLocations.Clear();
            if (db.Scheme.GetTablePathFromTableName("data-c") != "MEMORY")
                throw new Exception("An explicit memory location was lost.");
            RequireValue(db, "data-c", 1, 444);
            try
            {
                db.Scheme.RenameTable("data-b", "in-main");
                throw new Exception("A rename crossed storage directories.");
            }
            catch (DBreeze.Exceptions.DBreezeException e) when (e.InnerException is InvalidOperationException) { }
            RequireValue(db, "data-b", 1, 333);
            db.Scheme.RenameTable("data-a", "renamed");
            if (db.Scheme.GetTablePathFromTableName("data-a") != "" ||
                db.Scheme.GetTablePathFromTableName("renamed") != file)
                throw new Exception("Rename lost the original file number.");
            config.AlternativeTablesLocations["data-a"] = other;
            Put(db, "data-a", 1, 555);
            if (Path.GetDirectoryName(db.Scheme.GetTablePathFromTableName("data-a")) != other)
                throw new Exception("A reused name inherited its old placement.");
        }

        // The schema still persists a number, not a path. Supply the actual layout again.
        using var reopened = new DBreezeEngine(new DBreezeConfiguration
        {
            DBreezeDataFolderName = main,
            AlternativeTablesLocations = new() { ["data-c"] = "", ["data-*"] = other }
        });
        RequireValue(reopened, "renamed", 1, 111);
        RequireValue(reopened, "renamed", 2, 222);
        RequireValue(reopened, "data-a", 1, 555);
        RequireValue(reopened, "data-b", 1, 333);
        using var read = reopened.GetTransaction();
        if (read.Count("data-c") != 0)
            throw new Exception("Masked MEMORY contents survived the engine.");
    }

    private static void DeleteAfterClose()
    {
        string other = Directory.CreateDirectory("untouched").FullName;
        var cfg = new DBreezeConfiguration { DBreezeDataFolderName = Path.GetFullPath("before-delete") };
        using var db = new DBreezeEngine(cfg);
        Put(db, "bound", 1, 111);
        string file = db.Scheme.GetTablePathFromTableName("bound");
        WaitForClose(file);
        string[] extensions = { "", ".rol", ".rhp" };
        string sameNumber = Path.Combine(other, Path.GetFileName(file));
        foreach (var ext in extensions)
            File.WriteAllText(sameNumber + ext, "keep" + ext);
        cfg.AlternativeTablesLocations["bound"] = other;
        db.Scheme.DeleteTable("bound");
        foreach (var ext in extensions)
            if (File.Exists(file + ext) || File.ReadAllText(sameNumber + ext) != "keep" + ext)
                throw new Exception("Delete selected an unowned file: " + ext);
        if (db.Scheme.GetTablePathFromTableName("bound") != "")
            throw new Exception("Delete left an old binding.");
        Put(db, "bound", 2, 222);
        string newFile = db.Scheme.GetTablePathFromTableName("bound");
        if (Path.GetDirectoryName(newFile) != other || newFile == sameNumber)
            throw new Exception("Delete did not release the name for new placement.");
    }

    private static void BoundRestore()
    {
        var config = new DBreezeConfiguration { DBreezeDataFolderName = Path.GetFullPath("restore") };
        config.AlternativeTablesLocations["donor"] = Path.GetFullPath("donor");
        config.AlternativeTablesLocations["volatile"] = "";
        using var db = new DBreezeEngine(config);
        Put(db, "orders", 1, 11);
        Put(db, "donor", 2, 22);
        Put(db, "volatile", 3, 33);
        string dest = db.Scheme.GetTablePathFromTableName("orders");
        WaitForClose(dest);
        WaitForClose(db.Scheme.GetTablePathFromTableName("donor"));
        config.AlternativeTablesLocations = new() { ["donor"] = "", ["orders"] = "" };
        using (var tx = db.GetTransaction())
        {
            tx.SynchronizeTables("orders", "donor", "volatile");
            try
            {
                tx.RestoreTableFromTheOtherFile("orders", "volatile", true);
                throw new Exception("Restore consumed a memory donor.");
            }
            catch (NotSupportedException) { }
            tx.RestoreTableFromTheOtherFile("orders", "donor", true);
        }
        RequireValue(db, "orders", 2, 22);
        RequireValue(db, "volatile", 3, 33);
        if (db.Scheme.GetTablePathFromTableName("orders") != dest)
            throw new Exception("Restore redirected its destination.");
    }

    private static void WorkingFolder()
    {
        string start = Environment.CurrentDirectory;
        string folderB = Directory.CreateDirectory("working-b").FullName;
        try
        {
            var cfg = new DBreezeConfiguration { DBreezeDataFolderName = "relative-db" };
            cfg.AlternativeTablesLocations["cold-*"] = "relative-alt";
            using var db = new DBreezeEngine(cfg);
            Put(db, "original", 1, 11);
            string file = db.Scheme.GetTablePathFromTableName("original");
            if (!Path.IsPathFullyQualified(file))
                throw new Exception("Relative main file path.");
            WaitForClose(file);
            Environment.CurrentDirectory = folderB;
            RequireValue(db, "original", 1, 11);
            Put(db, "new", 1, 22);
            Put(db, "cold-table", 1, 33);
            if (db.Scheme.GetTablePathFromTableName("original") != file ||
                Path.GetDirectoryName(db.Scheme.GetTablePathFromTableName("new")) != Path.Combine(start, "relative-db") ||
                Path.GetDirectoryName(db.Scheme.GetTablePathFromTableName("cold-table")) != Path.Combine(start, "relative-alt") ||
                Directory.EnumerateFileSystemEntries(folderB).Any())
                throw new Exception("Working directory redirected a table.");
        }
        finally { Environment.CurrentDirectory = start; }
    }

    private static void MixedWorkingFolder()
    {
        string start = Environment.CurrentDirectory;
        string a = Directory.CreateDirectory("client-a").FullName;
        string b = Directory.CreateDirectory("client-b").FullName;
        using var handler = new RemoteTablesHandler(Path.GetFullPath("client-server"));
        DBreezeRemoteEngine Client(string name, bool late = false)
        {
            var cfg = new DBreezeConfiguration
            {
                Storage = Mode.RemoteInstance, DBreezeDataFolderName = name,
                RICommunicator = new Loopback(handler)
            };
            if (!late)
                cfg.AlternativeTablesLocations.Add("cold-*", "local");
            var db = new DBreezeRemoteEngine(cfg);
            // The remote engine binds configuration at first use.
            Environment.CurrentDirectory = name == "one" ? a : b;
            using (db.GetTransaction()) { }
            if (late)
                cfg.AlternativeTablesLocations.Add("cold-*", "local");
            return db;
        }

        try
        {
            foreach (string name in new[] { "one", "two" })
            {
                using var db = Client(name);
                Put(db, "cold-orders", 1, name == "one" ? 71 : 51);
                Put(db, "cold-old", 1, 42);
                Put(db, "server", 1, 11);
            }

            // Construct in B, initialize in A, then change the process directory
            // before the first lookup of either local table.
            using (var db = Client("one"))
            {
                Environment.CurrentDirectory = b;
                string path = db.Scheme.GetTablePathFromTableName("cold-orders");
                if (Path.GetDirectoryName(path) != Path.Combine(a, "local"))
                    throw new Exception("Client working directory redirected an existing table.");
                db.Scheme.DeleteTable("cold-old");
                RequireValue(db, "cold-orders", 1, 71);
                Put(db, "cold-orders", 1, 92);
                RequireValue(db, "server", 1, 11);
            }

            using (var db = Client("one", late: true))
            {
                Environment.CurrentDirectory = b;
                RequireValue(db, "cold-orders", 1, 92);
                Put(db, "cold-new", 1, 33);
                if (db.Scheme.IfUserTableExists("cold-old") ||
                    Path.GetDirectoryName(db.Scheme.GetTablePathFromTableName("cold-new")) != Path.Combine(a, "local"))
                    throw new Exception("A late client rule used a different base directory.");
            }

            using (var db = Client("two"))
            {
                RequireValue(db, "cold-orders", 1, 51);
                RequireValue(db, "cold-old", 1, 42);
            }

            Environment.CurrentDirectory = a;
            var config = new DBreezeConfiguration { Storage = Mode.MEMORY, DBreezeDataFolderName = Path.Combine(a, "memory") };
            config.Backup.BackupFolderName = Path.Combine(a, "backup");
            using var memory = new DBreezeEngine(config);
            Environment.CurrentDirectory = b;
            config.AlternativeTablesLocations.Add("cold-*", "archive-data");
            Put(memory, "cold-new", 1, 71);
            string file = memory.Scheme.GetTablePathFromTableName("cold-new");
            if (Path.GetDirectoryName(file) != Path.Combine(a, "archive-data") ||
                !File.Exists(file) || Directory.Exists(Path.Combine(b, "archive-data")))
                throw new Exception("Backup-enabled MEMORY used another working directory.");
        }
        finally { Environment.CurrentDirectory = start; }
    }

    private static void RejectDiskInMemory()
    {
        string dir = Path.GetFullPath("forbidden");
        var bad = new DBreezeConfiguration { Storage = Mode.MEMORY };
        bad.AlternativeTablesLocations["cold-*"] = dir;
        try
        {
            using var unexpected = new DBreezeEngine(bad);
            throw new Exception("MEMORY accepted disk placement.");
        }
        catch (InvalidOperationException) { }

        var cfg = new DBreezeConfiguration { Storage = Mode.MEMORY };
        using var db = new DBreezeEngine(cfg);
        Put(db, "cold-a", 1, 11);
        cfg.AlternativeTablesLocations["cold-*"] = dir;
        RequireValue(db, "cold-a", 1, 11);
        try
        {
            Put(db, "cold-b", 1, 22);
            throw new Exception("A late disk rule was applied.");
        }
        catch (DBreeze.Exceptions.DBreezeException e) when (e.GetBaseException() is InvalidOperationException) { }
        if (!db.DBisOperable || db.Scheme.IfUserTableExists("cold-b") || Directory.Exists(dir))
            throw new Exception("Rejected placement published a table or created a directory.");
        cfg.AlternativeTablesLocations.Clear();
        Put(db, "cold-b", 1, 22);
        if (db.Scheme.GetTablePathFromTableName("cold-b") != "10000002")
            throw new Exception("Rejected placement consumed a number.");
    }
}
