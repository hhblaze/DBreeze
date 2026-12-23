using System.Buffers.Binary;
using DBreeze;
using DBreeze.Deployment;
using DBreeze.Exceptions;
using DBreeze.Storage;
using DBreeze.Storage.RemoteInstance;
using Mode = DBreeze.DBreezeConfiguration.eStorage;

internal static class BackupActionTests
{
    private sealed class Link(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] packet) => handler.ParseProtocol(packet);
    }

    private static void Put(DBreezeEngine db, string name, int value)
    {
        using var tx = db.GetTransaction();
        tx.Insert(name, 1, value);
        tx.Commit();
    }

    private static void Verify(DBreezeEngine db, string name, int value)
    {
        using var tx = db.GetTransaction();
        var row = tx.Select<int, int>(name, 1);
        if (!row.Exists || row.Value != value) throw new Exception("Wrong row in " + name);
    }

    private static List<ulong> Resets(string folder)
    {
        var numbers = new List<ulong>();
        foreach (var path in Directory.GetFiles(folder, "dbreeze_ibp_*").OrderBy(p => p))
        {
            var bytes = File.ReadAllBytes(path);
            for (int i = 0; i < bytes.Length;)
            {
                int size = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(i));
                if (size < 9 || size > bytes.Length - i - 4) throw new Exception("Invalid backup record.");
                ulong number = BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(i + 4));
                if (number is 10000001 or 10000002 && bytes[i + 12] == 5)
                    numbers.Add(number);
                i += 4 + size;
            }
        }
        return numbers;
    }

    internal static void Run(string testRoot)
    {
        var home = Directory.CreateDirectory(Path.Combine(testRoot, "backup-actions-" + Guid.NewGuid().ToString("N"))).FullName;
        FixedFolders(home);
        RegisteredPlacement(Path.Combine(home, "placement"));
        foreach (var mode in new[] { "remote", "disk", "alternative", "memory", "volatile" })
        foreach (bool drop in new[] { false, true })
            Exercise(Path.Combine(home, mode + "-" + drop), mode, drop);
        foreach (bool drop in new[] { false, true })
            LockedAfterCommit(Path.Combine(home, "locked-" + drop), drop);
        Directory.Delete(home, recursive: true);
    }

    private static void RegisteredPlacement(string root)
    {
        string main = Path.Combine(root, "main"), first = Path.Combine(root, "original");
        string second = Path.Combine(root, "moved"), archive = Path.Combine(root, "archive");
        var rules = new Dictionary<string, string> { ["orders"] = first };
        var original = new VerifiedDiskPlacement(main, rules);
        var config = new DBreezeConfiguration { DBreezeDataFolderName = main, AlternativeTablesLocations = new(rules) };
        config.Backup.IncrementalBackupFileIntervalMin = 5;
        config.Backup.BackupFolderName = archive;
        using (var seed = new DBreezeEngine(config))
        {
            Put(seed, "orders", 71);
            Put(seed, "items", 11);
        }

        var backup = config.Backup;
        long Bytes() => Directory.GetFiles(archive, "dbreeze_ibp_*").Sum(p => new FileInfo(p).Length);
        DBreezeEngine OpenSource(VerifiedDiskPlacement approved) =>
            approved.Open(main, rules, c =>
            {
                c.Backup.IncrementalBackupFileIntervalMin = backup.IncrementalBackupFileIntervalMin;
                c.Backup.BackupFolderName = backup.BackupFolderName;
            });

        void Restore(string stage, VerifiedDiskPlacement approval, int value, bool later)
        {
            string dest = Path.Combine(root, stage);
            new BackupRestorer { DataBaseFolder = dest, BackupFolder = archive }.StartRestoration();
            byte[] schema = File.ReadAllBytes(Path.Combine(main, "_DBreezeSchema"));
            if (!schema.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(dest, "_DBreezeSchema"))))
                throw new Exception("Archive skipped a placement change at " + stage);

            if (approval != null)
            {
                try
                {
                    using var unapproved = new DBreezeEngine(dest);
                    throw new Exception("The restored registration was ignored.");
                }
                catch (DBreezeException e) when (e.GetBaseException() is InvalidDataException) { }
                // The restorer flattens numbered files. Approve only this closed copy.
                new VerifiedDiskPlacement(dest, []).ReplaceRegistration(approval);
            }

            long before = Bytes();
            using (var copy = new DBreezeEngine(dest))
            {
                Verify(copy, "orders", value);
                Verify(copy, "items", 11);
                if (later) Verify(copy, "later", 33);
                Put(copy, "orders", 900);
            }
            if (Bytes() != before) throw new Exception("The restored copy used the source archive.");
        }

        long initial = Bytes();
        try
        {
            using var inactive = new Backup();
            original.Register(inactive);
            throw new Exception("An inactive archive was accepted.");
        }
        catch (ArgumentException) { }
        original.Register(backup);
        if (Bytes() <= initial) throw new Exception("Registration is missing from the archive.");
        Restore("registered", original, 71, false);

        using (var db = OpenSource(original))
        {
            Verify(db, "orders", 71);
            Put(db, "orders", 93);
            Put(db, "later", 33);
        }
        Restore("extended", original, 93, true);

        Directory.CreateDirectory(second);
        foreach (string file in Directory.GetFiles(first))
            File.Copy(file, Path.Combine(second, Path.GetFileName(file)));
        rules["orders"] = second;
        var moved = new VerifiedDiskPlacement(main, rules);
        long oldSize = Bytes();
        byte[] snapshot = original.CaptureClosedFileSet();
        try
        {
            moved.ReplaceRegistration(moved, backup);
            throw new Exception("Stale approval accepted.");
        }
        catch (InvalidOperationException) { }
        if (Bytes() != oldSize) throw new Exception("Rejected update changed the archive.");
        string resource = Path.Combine(main, "_DBreezeResources");
        File.Move(resource, resource + ".held");
        try
        {
            moved.ReplaceRegistration(original, backup);
            throw new Exception("Incomplete resource files accepted.");
        }
        catch (FileNotFoundException) { }
        if (File.Exists(resource) || Bytes() != oldSize)
            throw new Exception("Rejected resource change affected the database or archive.");
        File.Move(resource + ".held", resource);
        // An incomplete move must publish neither a new rule nor a backup entry.
        string missing = Path.Combine(root, "unavailable");
        var incomplete = new VerifiedDiskPlacement(main, new Dictionary<string, string>(rules) { ["orders"] = missing });
        try
        {
            incomplete.ReplaceRegistration(original, backup);
            throw new Exception("Incomplete placement accepted.");
        }
        catch (IOException) { }
        if (Directory.Exists(missing) || Bytes() != oldSize)
            throw new Exception("Incomplete move created a folder or changed the archive.");
        var temporary = new VerifiedDiskPlacement(main, new Dictionary<string, string>(rules) { ["orders"] = "" });
        try
        {
            temporary.ReplaceRegistration(original, backup);
            throw new Exception("A disk table was registered as temporary.");
        }
        catch (InvalidDataException) { }
        if (Bytes() != oldSize) throw new Exception("Rejected storage mode change reached the archive.");
        string orderFile = Directory.GetFiles(second).Single(f => Path.GetExtension(f) == "");
        byte[] intact = File.ReadAllBytes(orderFile);
        var changed = (byte[])intact.Clone();
        changed[^1] ^= 1;
        File.WriteAllBytes(orderFile, changed);
        try
        {
            moved.RegisterCopyOf(original, backup);
            throw new Exception("Different table contents accepted.");
        }
        catch (InvalidDataException) { }
        if (Bytes() != oldSize) throw new Exception("Rejected copy changed the archive.");
        try
        {
            moved.RegisterMovedFileSet(original, snapshot, backup);
            throw new Exception("A different database accepted the move.");
        }
        catch (InvalidDataException) { }
        if (Bytes() != oldSize) throw new Exception("Rejected move changed the archive.");
        File.WriteAllBytes(orderFile, intact);
        moved.RegisterCopyOf(original, backup);
        Restore("checked", moved, 93, true);
        original.ReplaceRegistration(moved, backup);
        moved.ReplaceRegistration(original, backup);
        Restore("changed", moved, 93, true);
        snapshot = moved.CaptureClosedFileSet();
        original.RegisterMovedFileSet(moved, snapshot, backup);
        Restore("verified-move", original, 93, true);
        moved.ReplaceRegistration(original, backup);
        using (var db = OpenSource(moved))
        {
            Verify(db, "orders", 93);
            Put(db, "orders", 107);
        }
        moved.Unregister(backup);
        Restore("released", null, 107, true);
        using (var db = OpenSource(moved)) Verify(db, "orders", 107);
        using (var db = new DBreezeEngine(new DBreezeConfiguration
        {
            DBreezeDataFolderName = main, AlternativeTablesLocations = new() { ["orders"] = first }
        })) Verify(db, "orders", 93);
    }

    private static void FixedFolders(string root)
    {
        string previous = Environment.CurrentDirectory;
        string first = Directory.CreateDirectory(Path.Combine(root, "first")).FullName;
        string second = Directory.CreateDirectory(Path.Combine(root, "second")).FullName;
        string otherArchive = Directory.CreateDirectory(Path.Combine(second, "archive")).FullName;
        string otherTarget = Directory.CreateDirectory(Path.Combine(second, "dest")).FullName;
        try
        {
            Environment.CurrentDirectory = first;
            var config = new DBreezeConfiguration { DBreezeDataFolderName = Path.Combine(root, "source") };
            config.Backup.BackupFolderName = "archive";
            Environment.CurrentDirectory = second;
            using (var db = new DBreezeEngine(config))
            {
                Put(db, "orders", 71);
                Put(db, "obsolete", 41);
                db.Scheme.DeleteTable("obsolete");
            }
            if (config.Backup.BackupFolderName != "archive" || Directory.EnumerateFiles(otherArchive).Any())
                throw new Exception("Archive followed a later working directory.");

            Environment.CurrentDirectory = first;
            var restorer = new BackupRestorer { BackupFolder = "archive", DataBaseFolder = "dest" };
            bool attempted = false;
            void Move(BackupRestorer.BackupRestorationProcess progress)
            {
                if (attempted || progress.Finished) return;
                attempted = true;
                Environment.CurrentDirectory = second;
                restorer.DataBaseFolder = otherTarget;
                restorer.BackupFolder = otherArchive;
                try { restorer.StartRestoration(); }
                catch (InvalidOperationException) { return; }
                throw new Exception("A progress callback reentered its restorer.");
            }
            restorer.OnRestore += Move;
            restorer.StartRestoration();
            restorer.OnRestore -= Move;
            if (!attempted || Directory.EnumerateFiles(otherTarget).Any())
                throw new Exception("Restoration switched its destination during a callback.");
            using (var db = new DBreezeEngine(Path.Combine(first, "dest")))
            {
                Verify(db, "orders", 71);
                if (db.Scheme.IfUserTableExists("obsolete")) throw new Exception("Restored a deleted table.");
            }

            // An aborted notification must release the restorer for another call.
            restorer.BackupFolder = Path.Combine(first, "archive");
            void Stop(BackupRestorer.BackupRestorationProcess _) => throw new OperationCanceledException();
            restorer.OnRestore += Stop;
            try
            {
                restorer.StartRestoration();
                throw new Exception("The progress callback did not run.");
            }
            catch (OperationCanceledException) { }
            finally { restorer.OnRestore -= Stop; }
            restorer.StartRestoration();
            using (var db = new DBreezeEngine(otherTarget)) Verify(db, "orders", 71);
        }
        finally { Environment.CurrentDirectory = previous; }
    }

    private static void Exercise(string home, string mode, bool drop)
    {
        bool remote = mode == "remote";
        bool memory = mode is "memory" or "volatile";
        string server = Path.Combine(home, "server");
        string archive = Path.Combine(home, "archive");
        string dest = Directory.CreateDirectory(Path.Combine(home, "restored")).FullName;
        string folder = Path.Combine(home, "db");
        using var handler = remote ? new RemoteTablesHandler(server) : null;
        var c = new DBreezeConfiguration
        {
            Storage = remote ? Mode.RemoteInstance : mode == "memory" ? Mode.MEMORY : Mode.DISK,
            DBreezeDataFolderName = remote ? "db" : folder,
            RICommunicator = remote ? new Link(handler) : null
        };
        c.Backup.BackupFolderName = archive;
        if (mode is "alternative" or "volatile")
            foreach (string name in new[] { "incoming", "live" })
                c.AlternativeTablesLocations.Add(name, memory ? "" : Path.Combine(home, "other"));

        using (DBreezeEngine db = remote ? new DBreezeRemoteEngine(c) : new DBreezeEngine(c))
        {
            Put(db, "incoming", 71);
            if (!drop) Put(db, "live", 93);
            db.Scheme.RenameTable("incoming", "live");
            Verify(db, "live", 71);
            db.Scheme.RenameTable("live", "live");
            db.Scheme.RenameTable("missing", "live");
            if (drop)
            {
                db.Scheme.DeleteTable("live");
                db.Scheme.DeleteTable("live");
            }
        }

        ulong[] expected = memory ? Array.Empty<ulong>() :
            drop ? new ulong[] { 10000001, 10000001 } : new ulong[] { 10000001, 10000002, 10000002 };
        if (!Resets(archive).SequenceEqual(expected))
            throw new Exception("Wrong backup reset sequence for " + mode + " " + drop);

        string control = Path.Combine(dest, memory ? "10000001" : "10000003");
        File.WriteAllText(control, "unchanged");
        new BackupRestorer { DataBaseFolder = dest, BackupFolder = archive }.StartRestoration();
        if (File.ReadAllText(control) != "unchanged")
            throw new Exception("Restoration touched an unrelated number.");
        if (!memory)
        {
            string removed = drop ? "10000001" : "10000002";
            foreach (string ext in new[] { "", ".rol", ".rhp" })
            {
                if (File.Exists(Path.Combine(dest, removed + ext)))
                    throw new Exception("Removed file left in restored copy.");
                if (remote && !File.Exists(Path.Combine(server, "db", removed + ext)))
                    throw new Exception("Backup reset removed a server file.");
            }
            using var db = new DBreezeEngine(dest);
            if (db.Scheme.IfUserTableExists("incoming") || db.Scheme.IfUserTableExists("live") == drop)
                throw new Exception("Wrong restored schema.");
            if (!drop) Verify(db, "live", 71);
        }
    }

    private static void LockedAfterCommit(string home, bool drop)
    {
        string folder = Path.Combine(home, "db");
        string archive = Path.Combine(home, "archive");
        var c = new DBreezeConfiguration { DBreezeDataFolderName = folder };
        c.Backup.BackupFolderName = archive;
        using (var seed = new DBreezeEngine(c))
        {
            Put(seed, "incoming", 71);
            Put(seed, "live", 93);
        }
        using (var db = new DBreezeEngine(c))
        using (var busy = File.Open(Path.Combine(folder, "10000002"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            try
            {
                if (drop) db.Scheme.DeleteTable("live");
                else db.Scheme.RenameTable("incoming", "live");
                if (OperatingSystem.IsWindows()) throw new Exception("Expected a busy file.");
                // Unix permits unlinking an open file. Still verify the reset records and the restored database.
                if (File.Exists(busy.Name) || busy.Length == 0)
                    throw new Exception("Expected an unlinked, readable file.");
            }
            catch (DBreezeException ex) when (ex.GetBaseException() is IOException) { }
        }
        if (!Resets(archive).SequenceEqual(new ulong[] { 10000001, 10000002, 10000002 }))
            throw new Exception("A local cleanup error lost a committed schema change in backup.");
        string dest = Path.Combine(home, "restored");
        new BackupRestorer { DataBaseFolder = dest, BackupFolder = archive }.StartRestoration();
        if (Directory.GetFiles(dest, "10000002*").Length != 0)
            throw new Exception("The old destination was restored after the schema changed.");
        using var restored = new DBreezeEngine(dest);
        Verify(restored, drop ? "incoming" : "live", 71);
        if (restored.Scheme.IfUserTableExists(drop ? "live" : "incoming"))
            throw new Exception("Wrong schema after a cleanup error.");
    }
}
