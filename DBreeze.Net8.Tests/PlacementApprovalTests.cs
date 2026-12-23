using System.Reflection;
using System.Text;
using DBreeze;
using DBreeze.Deployment;
using DBreeze.Exceptions;
using DBreeze.LianaTrie;
using DBreeze.Storage;

internal static class PlacementApprovalTests
{
    private static readonly FieldInfo Hook = typeof(DBreezeEngine).Assembly
        .GetType("DBreeze.Storage.DurabilityTestHooks")!
        .GetField("Handler", BindingFlags.Static | BindingFlags.NonPublic);

    private static void Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}");
    }

    private static void Check(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!ok) throw new Exception($"Placement approval failed at line {line}");
    }

    internal static void Run(string root)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
        Approval(folder);
        CreateRegistered(Path.Combine(folder, "create-registered"));
        Registered(Path.Combine(folder, "registered"));
        RegistrationFiles(Path.Combine(folder, "registration-files"));
        RegistrationModes(Path.Combine(folder, "registration-modes"));
        RegistrationAuxiliaryFiles(Path.Combine(folder, "registration-auxiliary"));
        RegisteredAuxiliaryOpen(Path.Combine(folder, "registered-auxiliary"));
        ClosedMove(Path.Combine(folder, "closed-move"));
        RegistrationCopy(Path.Combine(folder, "registration-copy"));
        RegisteredRemote(Path.Combine(folder, "registered-remote"));
        RequireRegistration(Path.Combine(folder, "required"));
        RegisteredJournal(Path.Combine(folder, "journal-reuse"));
        RequireUserFiles(Path.Combine(folder, "user-files"));
        RenameSource(Path.Combine(folder, "rename-source"));
        if (OperatingSystem.IsWindows())
        {
            CopyFileIdentity(Path.Combine(folder, "copy-identity"));
            RegistrationFileLinks(Path.Combine(folder, "registration-links"));
            OpenFileLinks(Path.Combine(folder, "open-links"));
            WindowsFileSet(Path.Combine(folder, "file-set"));
            WindowsRollbackFiles(Path.Combine(folder, "rollback-files"));
            LiveWindowsFiles(Path.Combine(folder, "live-files"));
            NewWindowsFiles(Path.Combine(folder, "new-files"));
            SchemaRollbackCleanup(Path.Combine(folder, "schema-cleanup"));
            WindowsJournalFiles(Path.Combine(folder, "journal-files"));
            WindowsSystemTables(Path.Combine(folder, "system-files"));
        }
        InvalidRules(folder);
        TableNameEncoding(folder);
        Rename(folder);
        Recover(folder);
        if (Hook != null)
        {
            Rename(Path.Combine(folder, "mutated"), inPlace: true);
            Recover(Path.Combine(folder, "mutated"), inPlace: true);
        }
        foreach (bool alternate in new[] { false, true })
        foreach (bool delete in new[] { false, true })
            RecoveredPlacement(Path.Combine(folder, $"recovered-{alternate}-{delete}"), alternate, delete);
    }

    private static void Put(DBreezeEngine db, string name, int value)
    {
        using var tx = db.GetTransaction();
        tx.Insert(name, 1, value);
        tx.Commit();
    }

    private static int Read(DBreezeEngine db, string name)
    {
        using var tx = db.GetTransaction();
        var row = tx.Select<int, int>(name, 1);
        Check(row.Exists);
        return row.Value;
    }

    private static Dictionary<string, byte[]> Files(string home) =>
        Directory.GetFiles(home, "*", SearchOption.AllDirectories).ToDictionary(p => p, File.ReadAllBytes);

    private static void Unchanged(string home, Dictionary<string, byte[]> saved)
    {
        Check(Directory.GetFiles(home, "*", SearchOption.AllDirectories).Length == saved.Count);
        foreach (var pair in saved)
            Check(File.ReadAllBytes(pair.Key).AsSpan().SequenceEqual(pair.Value));
    }

    private static void Registered(string root)
    {
        string main = Path.Combine(root, "main"), alt = Path.Combine(root, "alt");
        string other = Path.Combine(root, "other"), copy = Path.Combine(root, "copy");
        var rules = new Dictionary<string, string> { ["b"] = alt, ["cache*"] = "" };
        var approved = new VerifiedDiskPlacement(main, rules);
        DBreezeConfiguration Options() => new()
        {
            DBreezeDataFolderName = main,
            AlternativeTablesLocations = new(rules)
        };
        static void Reject(Action open)
        {
            try { open(); }
            catch (DBreezeException e) when (e.GetBaseException() is InvalidDataException) { return; }
            throw new Exception("Unregistered placement was accepted.");
        }

        Expect<FileNotFoundException>(() => approved.Register());
        Check(!Directory.Exists(main));
        using (var seed = new DBreezeEngine(Options()))
        {
            Put(seed, "a", 11);
            Put(seed, "b", 12);
            Put(seed, "later", 13);
        }
        using (var seed = new DBreezeEngine(other))
        {
            Put(seed, "a", 51);
            Put(seed, "b", 52);
        }
        var saved = Files(other);
        approved.Register();
        Expect<InvalidOperationException>(() => approved.Register());
        var wrong = new VerifiedDiskPlacement(main, [new("b", other)]);
        Expect<InvalidOperationException>(() => wrong.Unregister());
        Expect<InvalidOperationException>(() => approved.ReplaceRegistration(wrong));

        // A complete copy still needs approval for its new main directory.
        string replica = Path.Combine(root, "replica");
        Directory.CreateDirectory(replica);
        foreach (string file in Directory.GetFiles(main))
            File.Copy(file, Path.Combine(replica, Path.GetFileName(file)));
        var clone = new VerifiedDiskPlacement(replica, rules);
        Reject(() => clone.Open(replica, rules).Dispose());
        clone.ReplaceRegistration(approved);
        using (var db = clone.Open(replica, rules)) Check(Read(db, "a") == 11);
        string pointer = Path.Combine(replica, "_DBreezeSchema.rhp");
        byte[] clean = File.ReadAllBytes(pointer);
        File.WriteAllBytes(pointer, [128, 0, 0, 0, 0, 0, 0, 1]);
        var pending = Files(replica);
        Expect<InvalidOperationException>(() => clone.Unregister());
        Unchanged(replica, pending);
        File.WriteAllBytes(pointer, clean);
        using (var config = new DBreezeConfiguration { DBreezeDataFolderName = replica })
        using (var tree = new LTrie(new StorageLayer(Path.Combine(replica, "_DBreezeSchema"), new TrieSettings(), config)))
        {
            tree.Add(DiskPlacementRecord.Key, [2]);
            tree.Commit();
        }
        Reject(() => clone.Open(replica, rules).Dispose());

        var before = Files(root);
        Reject(() => new DBreezeEngine(main).Dispose());
        foreach (string path in new[] { other, "", copy })
        {
            var options = Options();
            options.AlternativeTablesLocations["b"] = path;
            Reject(() => new DBreezeEngine(options).Dispose());
        }
        var reversed = Options();
        reversed.AlternativeTablesLocations = new(rules.Reverse());
        Reject(() => new DBreezeEngine(reversed).Dispose());
        Unchanged(root, before);

        var cfg = Options();
        cfg.AlternativeTablesLocations["b"] = Path.Combine(alt, ".");
        using (var db = new DBreezeEngine(cfg))
        {
            Expect<IOException>(() => approved.Unregister());
            cfg.AlternativeTablesLocations["b"] = other;
            cfg.AlternativeTablesLocations = new() { ["b"] = other, ["later"] = "" };
            Check(Read(db, "b") == 12 && Read(db, "later") == 13);
            Put(db, "b", 92);
            Put(db, "cache-one", 22);
            Check(db.Scheme.GetTablePathFromTableName("cache-one") == "MEMORY");
            Check(db.Scheme.GetUserTableNamesStartingWith("").Count == 4);
        }
        Unchanged(other, saved);

        WriteDecision(main);
        before = Files(root);
        Expect<InvalidOperationException>(() => approved.Unregister());
        Reject(() => new DBreezeEngine(main).Dispose());
        Unchanged(root, before);
        using (var db = new DBreezeEngine(Options())) Check(Read(db, "b") == 92);

        Directory.CreateDirectory(copy);
        foreach (string file in Directory.GetFiles(alt))
            File.Copy(file, Path.Combine(copy, Path.GetFileName(file)));
        var movedRules = new Dictionary<string, string>(rules) { ["b"] = copy };
        var moved = new VerifiedDiskPlacement(main, movedRules);
        moved.ReplaceRegistration(approved);
        Reject(() => new DBreezeEngine(Options()).Dispose());
        using (var db = moved.Open(main, movedRules))
        {
            Check(Read(db, "b") == 92);
            Put(db, "b", 93);
        }
        moved.Unregister();
        using (var db = new DBreezeEngine(Options())) Check(Read(db, "b") == 92);
        using (var db = moved.Open(main, movedRules)) Check(Read(db, "b") == 93);
        Unchanged(other, saved);
    }

    private static void Approval(string root)
    {
        string main = Path.Combine(root, "first");
        string other = Path.Combine(root, "second");
        string copy = Path.Combine(root, "copy");
        using (var db = new DBreezeEngine(main)) Put(db, "orders", 71);
        using (var db = new DBreezeEngine(other)) Put(db, "orders", 51);

        var rules = new Dictionary<string, string> { ["cache*"] = "" };
        var placement = new VerifiedDiskPlacement(main, rules);
        rules["orders"] = other;
        var before = Files(root);
        bool ran = false;
        Expect<InvalidOperationException>(() => placement.Open(main, rules, _ => ran = true).Dispose());
        Expect<InvalidOperationException>(() => placement.Open(other, []).Dispose());
        Expect<InvalidOperationException>(() => placement.Open(main, []).Dispose());
        Check(!ran);
        Unchanged(root, before);
        Check(!Directory.Exists(copy));

        Directory.CreateDirectory(copy);
        foreach (string file in Directory.GetFiles(main, "10000001*"))
            File.Copy(file, Path.Combine(copy, Path.GetFileName(file)));
        rules["orders"] = copy;
        var moved = new VerifiedDiskPlacement(main, rules);
        Expect<InvalidOperationException>(() => moved.Open(main, rules.Reverse()).Dispose());
        Expect<ArgumentException>(() => new VerifiedDiskPlacement("relative", rules));
        Expect<ArgumentException>(() => new VerifiedDiskPlacement(main, [new("orders", "relative")]));
        Expect<ArgumentException>(() => new VerifiedDiskPlacement(main, [new("cache*", ""), new("cache*more", copy)]));
        Expect<DBreezeException>(() => new VerifiedDiskPlacement(main, [new("orders#", copy)]));
        Expect<ArgumentNullException>(() => new VerifiedDiskPlacement(main, [new("orders", null)]));
        var request = new Dictionary<string, string>(rules);
        request["orders"] = Path.Combine(copy, ".");
        using (var db = moved.Open(main + Path.DirectorySeparatorChar, request))
        {
            request["orders"] = other;
            Check(Read(db, "orders") == 71);
            Put(db, "orders", 93);
            Put(db, "cache-one", 22);
            Check(db.Scheme.GetTablePathFromTableName("cache-one") == "MEMORY");
        }
        using (var db = moved.Open(main, rules)) Check(Read(db, "orders") == 93);
        using (var db = new DBreezeEngine(main)) Check(Read(db, "orders") == 71);
        using (var db = new DBreezeEngine(other)) Check(Read(db, "orders") == 51);
    }

    private static void TableNameEncoding(string folder)
    {
        const string replacement = "x\uFFFD", pair = "x\U00010400";
        string main = Path.Combine(folder, "names"), alt = Path.Combine(folder, "names-alt");
        DBreezeEngine Open() => new(new DBreezeConfiguration
        {
            DBreezeDataFolderName = main,
            AlternativeTablesLocations = new() { ["x*"] = alt }
        });

        static void Reject(Action action)
        {
            try { action(); }
            catch (Exception e) when (e.GetBaseException() is EncoderFallbackException) { return; }
            throw new Exception("A malformed table name matched a schema key.");
        }

        using (var db = Open())
        {
            Put(db, replacement, 71);
            Put(db, pair, 31);
        }
        var before = Files(main);
        var other = Files(alt);
        using (var db = Open())
        {
            var schema = db.Scheme;
            foreach (string name in new[] { "x\uD801", "x\uDC00" })
            {
                Reject(() => DBreeze.SchemeInternal.DbUserTables.UserTableNameIsOk(name));
                Reject(() => schema.GetTablePathFromTableName(name));
                Reject(() => schema.GetUserTableNamesStartingWith(name));
                Reject(() => schema.IfUserTableExists(name));
                Reject(() => schema.DeleteTable(name));
                Reject(() => schema.RenameTable(name, "x-new"));
                Reject(() => schema.RenameTable(pair, name));
                Reject(() => Read(db, name));
                Reject(() => Put(db, name, 92));
                Reject(() => Put(db, name + "-new", 93));
                using var tx = db.GetTransaction();
                Reject(() => tx.RestoreTableFromTheOtherFile(pair, name, true));
                Reject(() => tx.RestoreTableFromTheOtherFile(name, pair, true));
                Check(db.DBisOperable);
            }
            Check(schema.GetUserTableNamesStartingWith("x").Count == 2);
            Check(schema.GetUserTableNamesStartingWith(pair).Single() == pair);
            Check(schema.GetUserTableNamesStartingWith(replacement).Single() == replacement);
        }
        Unchanged(main, before);
        Unchanged(alt, other);
        using (var db = Open())
        {
            Check(Read(db, replacement) == 71 && Read(db, pair) == 31);
            using var tx = db.GetTransaction();
            tx.SynchronizeTables("x*");
            tx.Insert(pair, 1, 32);
            Reject(() => tx.Insert("x\uD801", 1, 94));
            Reject(() => tx.Select<int, int>("x\uDC00", 1));
            tx.Commit();
        }
        using (var db = Open())
            Check(Read(db, replacement) == 71 && Read(db, pair) == 32);
    }

    private static void InvalidRules(string root)
    {
        string main = Path.Combine(root, "invalid");
        var cfg = new DBreezeConfiguration { DBreezeDataFolderName = main };
        cfg.AlternativeTablesLocations.Add("valid", "");
        cfg.AlternativeTablesLocations["broken#/"] = root;
        Expect<DBreezeException>(() => new DBreezeEngine(cfg).Dispose());
        Check(!Directory.Exists(main) && cfg.AlternativeTablesLocations.Count == 2);
        cfg.AlternativeTablesLocations = new() { [""] = root };
        Expect<DBreezeException>(() => new DBreezeEngine(cfg).Dispose());
        cfg.AlternativeTablesLocations = new() { ["bad"] = null };
        Expect<ArgumentNullException>(() => new DBreezeEngine(cfg).Dispose());
        cfg.AlternativeTablesLocations["bad"] = "  ";
        Expect<ArgumentException>(() => new DBreezeEngine(cfg).Dispose());
        cfg.AlternativeTablesLocations = null;
        Expect<ArgumentNullException>(() => new DBreezeEngine(cfg).Dispose());
        Check(!Directory.Exists(main));
        cfg.AlternativeTablesLocations = new() { ["cache*tail#"] = "", ["temp$extra#"] = "" };
        using var db = new DBreezeEngine(cfg);
        Put(db, "seed", 7);
        Put(db, "cache-one", 42);
        Put(db, "temp-two", 43);
        Check(db.Scheme.GetTablePathFromTableName("cache-one") == "MEMORY");
        Check(db.Scheme.GetTablePathFromTableName("temp-two") == "MEMORY");
        cfg.AlternativeTablesLocations["bad#"] = root;
        Check(Read(db, "seed") == 7);
        Expect<DBreezeException>(() => Put(db, "next", 8));
        Check(db.DBisOperable && !db.Scheme.IfUserTableExists("next"));
        Interlocked.Exchange(ref cfg.AlternativeTablesLocations, new());
        Put(db, "next", 9);
        Check(Path.GetFileName(db.Scheme.GetTablePathFromTableName("next")) == "10000004");
        Interlocked.Exchange(ref cfg.AlternativeTablesLocations, new() { ["later"] = null });
        Expect<DBreezeException>(() => Put(db, "later", 3));
        Check(db.DBisOperable && !db.Scheme.IfUserTableExists("later"));
        Interlocked.Exchange(ref cfg.AlternativeTablesLocations, new() { ["#/id"] = "" });
        Put(db, "orders/id", 81);
        Check(db.Scheme.GetTablePathFromTableName("orders/id") == "MEMORY");
        Interlocked.Exchange(ref cfg.AlternativeTablesLocations, new() { ["$"] = "" });
        Put(db, "standalone", 82);
        Check(db.Scheme.GetTablePathFromTableName("standalone") == "MEMORY");
        Interlocked.Exchange(ref cfg.AlternativeTablesLocations, new() { ["*"] = "" });
        Put(db, "sub/path", 83);
        Check(db.Scheme.GetTablePathFromTableName("sub/path") == "MEMORY");
    }

    private static void Rename(string root, bool inPlace = false)
    {
        string main = Path.Combine(root, "rename"), alt = Path.Combine(root, "other");
        using (var seed = new DBreezeEngine(main)) Put(seed, "a", 41);
        var cfg = new DBreezeConfiguration { DBreezeDataFolderName = main };
        cfg.AlternativeTablesLocations["b"] = alt;
        using var db = new DBreezeEngine(cfg);
        // Both valid sets keep a and b on different disks. Mixing the first
        // source and second destination incorrectly permits a rename.
        bool swapped = false;
        Hook?.SetValue(null, (Action<string>)(point =>
        {
            if (point != "scheme.rename.source-location") return;
            if (inPlace)
            {
                cfg.AlternativeTablesLocations.Clear();
                cfg.AlternativeTablesLocations["a"] = alt;
            }
            else Interlocked.Exchange(ref cfg.AlternativeTablesLocations, new() { ["a"] = alt });
            swapped = true;
        }));
        try
        {
            Expect<DBreezeException>(() => db.Scheme.RenameTable("a", "b"));
            Check(Hook == null || swapped);
        }
        finally { Hook?.SetValue(null, null); }
        Check(db.Scheme.IfUserTableExists("a") && !db.Scheme.IfUserTableExists("b"));
        Interlocked.Exchange(ref cfg.AlternativeTablesLocations, new());
        db.Scheme.RenameTable("a", "b");
        Check(Read(db, "b") == 41 && !Directory.Exists(alt));
    }

    private static void Recover(string root, bool inPlace = false)
    {
        string path = Path.Combine(root, "journal");
        string other = Path.Combine(root, "wrong");
        using (var db = new DBreezeEngine(path))
        {
            Put(db, "a", 11);
            Put(db, "b", 12);
        }
        WriteDecision(path);
        var approved = new VerifiedDiskPlacement(path, []);
        var saved = Files(path);
        Expect<InvalidOperationException>(() => approved.Open(path, [new("b", other)]).Dispose());
        var cfg = new DBreezeConfiguration { DBreezeDataFolderName = path };
        cfg.AlternativeTablesLocations.Add("b#", other);
        Expect<DBreezeException>(() => new DBreezeEngine(cfg).Dispose());
        Unchanged(path, saved);

        cfg.AlternativeTablesLocations.Clear();
        bool swapped = false;
        Hook?.SetValue(null, (Action<string>)(point =>
        {
            if (point != "engine.locations-validated") return;
            if (inPlace) cfg.AlternativeTablesLocations["b"] = other;
            else Interlocked.Exchange(ref cfg.AlternativeTablesLocations, new() { ["b"] = other });
            swapped = true;
        }));
        try
        {
            using var db = new DBreezeEngine(cfg);
            Check(Hook == null || swapped);
            Check(!Directory.Exists(other));
            Interlocked.Exchange(ref cfg.AlternativeTablesLocations, new());
            Check(Read(db, "a") == 11 && Read(db, "b") == 12);
        }
        finally { Hook?.SetValue(null, null); }
        using var reopened = approved.Open(path, []);
        Check(Read(reopened, "a") == 11 && Read(reopened, "b") == 12);
    }

    private static void WriteDecision(string path, bool includesQueue = false)
    {
        string journal = Path.Combine(path, "_DBreezeTranJrnl");
        using (var options = new DBreezeConfiguration { DBreezeDataFolderName = path })
        using (var trie = new LTrie(new StorageLayer(journal, new TrieSettings(), options)))
        {
            byte[] key = [0, 0, 0, 0, 0, 0, 0, 1];
            string queue = includesQueue ? " dbreezeTextQueue=\"1\"" : "";
            byte[] value = Encoding.UTF8.GetBytes($"<ArrayOfString dbreezeStores=\"DD\"{queue}><string>a</string><string>b</string></ArrayOfString>");
            trie.Add(ref key, ref value);
            trie.Commit();
        }
    }

    private static void RecoveredPlacement(string folder, bool alternate, bool delete)
    {
        string main = Path.Combine(folder, "main"), alt = Path.Combine(folder, "alt");
        string other = Path.Combine(folder, "other");
        DBreezeConfiguration Original()
        {
            var c = new DBreezeConfiguration { DBreezeDataFolderName = main };
            if (alternate) c.AlternativeTablesLocations["b"] = alt;
            return c;
        }
        using (var seed = new DBreezeEngine(Original()))
        {
            Put(seed, "a", 11);
            Put(seed, "b", 12);
            Put(seed, "later", 13);
        }
        using (var seed = new DBreezeEngine(other))
        {
            Put(seed, "a", 51);
            Put(seed, "b", 52);
        }
        WriteDecision(main);
        var saved = Files(other);
        var cfg = Original();
        using (var db = new DBreezeEngine(cfg))
        {
            // No concurrent mutation. The recovery decision and all associated I/O
            // have finished before the application replaces the whole field.
            Interlocked.Exchange(ref cfg.AlternativeTablesLocations,
                new() { ["b"] = other, ["later"] = "" });
            string expected = Path.Combine(alternate ? alt : main, "10000002");
            Check(db.Scheme.GetTablePathFromTableName("b") == expected);
            Check(db.Scheme.GetTablePathFromTableName("later") == "MEMORY");
            if (delete)
            {
                db.Scheme.DeleteTable("b");
                Check(!File.Exists(expected) && !db.Scheme.IfUserTableExists("b"));
                cfg.AlternativeTablesLocations["b"] = "";
                Put(db, "b", 72);
                Check(db.Scheme.GetTablePathFromTableName("b") == "MEMORY");
            }
            else
            {
                Check(Read(db, "b") == 12);
                Put(db, "b", 92);
                // The recovered source stays bound. The destination must use
                // the current rules, even if they now also redirect the source.
                cfg.AlternativeTablesLocations["elsewhere"] = other;
                Expect<DBreezeException>(() => db.Scheme.RenameTable("b", "elsewhere"));
                if (alternate) cfg.AlternativeTablesLocations["renamed"] = alt;
                db.Scheme.RenameTable("b", "renamed");
                Check(db.Scheme.GetTablePathFromTableName("renamed") == expected);
                Check(Read(db, "renamed") == 92);
                Interlocked.Exchange(ref cfg.AlternativeTablesLocations, Original().AlternativeTablesLocations);
                db.Scheme.RenameTable("renamed", "b");
            }
        }
        Unchanged(other, saved);
        using var owner = new DBreezeEngine(Original());
        Check(Read(owner, "a") == 11 && Read(owner, "later") == 13);
        if (!delete) Check(Read(owner, "b") == 92);
        using var neighbour = new DBreezeEngine(other);
        Check(Read(neighbour, "b") == 52);
    }

    private sealed class Link(DBreeze.Storage.RemoteInstance.RemoteTablesHandler handler)
        : DBreeze.Storage.RemoteInstance.IRemoteInstanceCommunicator
    {
        internal int Opens, Closes;
        public byte[] Send(byte[] request)
        {
            if (request[1] == 1) Opens++;
            if (request[1] == 2) Closes++;
            return handler.ParseProtocol(request);
        }
    }

    private static void RegisteredRemote(string root)
    {
        string main = Path.Combine(root, "db");
        string other = Directory.CreateDirectory(Path.Combine(root, "other")).FullName;
        var rules = new Dictionary<string, string> { ["orders"] = other };
        var placement = new VerifiedDiskPlacement(main, rules);

        // A prior offline move left the old copy under the same table number.
        using (var seed = new DBreezeEngine(main)) Put(seed, "orders", 51);
        foreach (string ext in new[] { "", ".rol", ".rhp" })
            File.Copy(Path.Combine(main, "10000001" + ext), Path.Combine(other, "10000001" + ext));
        using (var local = placement.Open(main, rules)) Put(local, "orders", 71);
        placement.Register();

        using var server = new DBreeze.Storage.RemoteInstance.RemoteTablesHandler(root);
        var link = new Link(server);
        DBreezeRemoteEngine OpenRemote() => new(new DBreezeConfiguration
        {
            Storage = DBreezeConfiguration.eStorage.RemoteInstance,
            DBreezeDataFolderName = "db", RICommunicator = link
        });
        var before = Files(root);
        using (var remote = OpenRemote())
        {
            void Reject(Action open)
            {
                try { open(); }
                catch (DBreezeException e) when (e.GetBaseException() is InvalidDataException) { return; }
                throw new Exception("RemoteInstance ignored a registered disk placement.");
            }
            Reject(() => remote.GetTransaction().Dispose());
            Reject(() => _ = remote.Scheme);
            Check(link.Opens == 1 && link.Closes == 1);
            Unchanged(root, before);
        }
        using (var local = placement.Open(main, rules)) Check(Read(local, "orders") == 71);
        placement.Unregister();
        using (var remote = OpenRemote()) Check(Read(remote, "orders") == 51);

        // A registration can be the only schema key, with no counter yet.
        string empty = Path.Combine(root, "empty");
        using (var seed = new DBreezeEngine(empty)) { }
        var approvedEmpty = new VerifiedDiskPlacement(empty, new Dictionary<string, string>());
        approvedEmpty.Register();
        link.Opens = link.Closes = 0;
        using (var remote = new DBreezeRemoteEngine(new DBreezeConfiguration
        {
            Storage = DBreezeConfiguration.eStorage.RemoteInstance,
            DBreezeDataFolderName = "empty", RICommunicator = link
        }))
        {
            try { _ = remote.Scheme; throw new Exception("Empty registered schema accepted."); }
            catch (DBreezeException e) when (e.GetBaseException() is InvalidDataException) { }
            Check(link.Opens == 1 && link.Closes == 1);
        }
        approvedEmpty.Unregister();
    }

    private static void RequireRegistration(string root)
    {
        string main = Path.Combine(root, "db");
        string other = Path.Combine(root, "b");
        var rules = new Dictionary<string, string> { ["b"] = other };
        var placement = new VerifiedDiskPlacement(main, rules);
        DBreezeEngine Open() => placement.OpenRegistered(main, rules);
        void Refuse<T>() where T : Exception
        {
            try { Open().Dispose(); }
            catch (DBreezeException e) when (e.GetBaseException() is T) { return; }
            throw new Exception($"OpenRegistered should reject this database with {typeof(T).Name}.");
        }

        Refuse<DirectoryNotFoundException>();
        Check(!Directory.Exists(root));
        Directory.CreateDirectory(main);
        Refuse<FileNotFoundException>();
        Check(!Directory.EnumerateFileSystemEntries(main).Any());

        // An older copy in the right folder can predate the registration.
        using (var seed = placement.Open(main, rules))
        {
            Put(seed, "a", 11);
            Put(seed, "b", 12);
        }
        var originalSchema = Files(main).Where(pair => Path.GetFileName(pair.Key).StartsWith(
            "_DBreezeSchema", StringComparison.Ordinal)).ToArray();
        Check(originalSchema.Length == 3);
        placement.Register();
        var registered = Files(main);
        foreach (var pair in originalSchema) File.WriteAllBytes(pair.Key, pair.Value);
        WriteDecision(main);
        var before = Files(root);
        using (File.Open(Path.Combine(main, "_DBreezeTranJrnl"), FileMode.Open, FileAccess.Read, FileShare.None))
            Refuse<InvalidDataException>();
        Unchanged(root, before);

        // Restore only the registered schema. Its journal must still recover.
        foreach (var pair in originalSchema) File.WriteAllBytes(pair.Key, registered[pair.Key]);
        using (var db = Open())
        {
            Check(Read(db, "a") == 11 && Read(db, "b") == 12);
            Put(db, "fresh", 13);
        }
        var wrong = new VerifiedDiskPlacement(main, []);
        Expect<DBreezeException>(() => wrong.OpenRegistered(main, []).Dispose());

        foreach (string file in new[] { "_DBreezeSchema", "_DBreezeTranJrnl" })
        {
            string path = Path.Combine(main, file);
            foreach (string suffix in new[] { "", ".rol", ".rhp" })
            {
                string missing = path + suffix;
                string hold = missing + ".original";
                File.Move(missing, hold);
                before = Files(root);
                Refuse<FileNotFoundException>();
                Unchanged(root, before);
                File.Move(hold, missing);
            }
            byte[] data = File.ReadAllBytes(path);
            foreach (int length in new[] { 0, 63 })
            {
                File.WriteAllBytes(path, data[..length]);
                before = Files(root);
                Refuse<InvalidDataException>();
                Unchanged(root, before);
            }
            File.WriteAllBytes(path, data);
        }
        using (var db = Open()) Check(Read(db, "fresh") == 13);
        placement.Unregister();
        Refuse<InvalidDataException>();
        using (var legacy = placement.Open(main, rules)) Check(Read(legacy, "fresh") == 13);
    }

    private static void RequireUserFiles(string root)
    {
        string main = Path.Combine(root, "db");
        string other = Path.Combine(root, "other");
        var rules = new Dictionary<string, string> { ["b"] = other, ["cache"] = "" };
        var placement = new VerifiedDiskPlacement(main, rules);
        DBreezeEngine Open() => placement.OpenRegistered(main, rules);
        static void Refuse<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (Exception e) when (e.GetBaseException() is T) { return; }
            throw new Exception($"Expected {typeof(T).Name} for unavailable user table.");
        }
        using (var seed = placement.Open(main, rules))
        {
            Put(seed, "a", 11);
            Put(seed, "b", 12);
            Put(seed, "cache", 13);
        }
        placement.Register();
        string a = Directory.GetFiles(main).Single(p => ulong.TryParse(Path.GetFileName(p), out _));
        string b = Directory.GetFiles(other).Single(p => ulong.TryParse(Path.GetFileName(p), out _));
        void CheckBoth<T>() where T : Exception
        {
            var before = Files(root);
            using (var engine = Open())
            {
                Check(Read(engine, "a") == 11);
                Refuse<T>(() => Read(engine, "b"));
                Refuse<T>(() => Put(engine, "b", 50));
            }
            Unchanged(root, before);
        }

        string parked = Path.Combine(root, "parked");
        Directory.Move(other, parked);
        CheckBoth<DirectoryNotFoundException>();
        Check(!Directory.Exists(other));
        Directory.Move(parked, other);
        foreach (var suffix in new[] { "", ".rol", ".rhp" })
        {
            File.Move(b + suffix, b + suffix + ".saved");
            CheckBoth<FileNotFoundException>();
            File.Move(b + suffix + ".saved", b + suffix);
        }
        byte[] intact = File.ReadAllBytes(b);
        foreach (int length in new[] { 0, 63 })
        {
            File.WriteAllBytes(b, intact[..length]);
            CheckBoth<InvalidDataException>();
        }
        File.WriteAllBytes(b, intact);
        File.Move(a, a + ".saved");
        using (var engine = Open())
            Refuse<FileNotFoundException>(() => Read(engine, "a"));
        Check(!File.Exists(a));
        File.Move(a + ".saved", a);

        // A missing second participant must be caught before finalizing a.
        WriteDecision(main);
        string marker = a + ".rhp";
        byte[] clear = File.ReadAllBytes(marker);
        File.WriteAllBytes(marker, new byte[] { 0, 0, 0, 0, 0, 0, 0, 1 });
        File.Move(b + ".rol", b + ".saved");
        var pending = Files(root);
        Refuse<FileNotFoundException>(() => Open().Dispose());
        Unchanged(root, pending);
        File.Move(b + ".saved", b + ".rol");
        File.WriteAllBytes(marker, clear);

        using (var engine = Open())
        {
            Check(Read(engine, "a") == 11 && Read(engine, "b") == 12);
            using (var tx = engine.GetTransaction())
            {
                Check(!tx.Select<int, int>("cache", 1).Exists);
                Check(!tx.Select<int, int>("unknown", 1).Exists);
            }
            Put(engine, "new-table", 21);
            Put(engine, "cache", 14);
            using (var tx = engine.GetTransaction())
            {
                tx.SynchronizeTables("a", "b");
                tx.RestoreTableFromTheOtherFile("a", "b", true);
                Check(!tx.Select<int, int>("b", 1).Exists);
                tx.Commit();
            }
            Check(Read(engine, "a") == 12 && !File.Exists(b));

            // A foreign file at the previous donor path must not be adopted.
            File.WriteAllBytes(b + ".rol", new byte[] { 42 });
            Refuse<IOException>(() => Put(engine, "b", 41));
            Check(!File.Exists(b) && File.ReadAllBytes(b + ".rol").SequenceEqual(new byte[] { 42 }));
            File.Move(b + ".rol", b + ".conflict");
            Put(engine, "b", 42);
            Check(Read(engine, "b") == 42);
        }
        using (var engine = Open())
        {
            Check(Read(engine, "new-table") == 21 && Read(engine, "b") == 42);
            using var tx = engine.GetTransaction();
            tx.SynchronizeTables("a", "b");
            tx.RestoreTableFromTheOtherFile("a", "b", true);
            tx.Commit();
        }
        using (var engine = Open())
        {
            Check(Read(engine, "a") == 42);
            // After restart the reason for the donor's absence is unknown.
            Refuse<FileNotFoundException>(() => Read(engine, "b"));
            Refuse<FileNotFoundException>(() => Put(engine, "b", 43));
            Check(!File.Exists(b));
        }
        using (var legacy = placement.Open(main, rules))
        {
            Put(legacy, "b", 44);
            Check(Read(legacy, "b") == 44);
        }
    }

    private static void RenameSource(string folder)
    {
        foreach (bool strict in new[] { false, true })
        foreach (bool alt in new[] { false, true })
        {
            string root = Path.Combine(folder, $"{strict}-{alt}");
            string main = Path.Combine(root, "main");
            var rules = new Dictionary<string, string>();
            if (alt) rules["*"] = Path.Combine(root, "tables");
            var placement = new VerifiedDiskPlacement(main, rules);
            DBreezeEngine Open() => strict ? placement.OpenRegistered(main, rules) : placement.Open(main, rules);
            string src, dst;
            using (var seed = placement.Open(main, rules))
            {
                Put(seed, "incoming", 71);
                Put(seed, "live", 93);
                Put(seed, "orders", 41);
                src = seed.Scheme.GetTablePathFromTableName("incoming");
                dst = seed.Scheme.GetTablePathFromTableName("live");
            }
            if (strict) placement.Register();
            void Refuse(DBreezeEngine db, string target = "live")
            {
                try { db.Scheme.RenameTable("incoming", target); }
                catch (DBreezeException e) when (e.GetBaseException() is IOException or InvalidDataException or InvalidOperationException)
                {
                    Check(db.Scheme.GetTablePathFromTableName("incoming") == src);
                    Check(db.Scheme.GetTablePathFromTableName("live") == dst);
                    Check(!db.Scheme.IfUserTableExists("unused"));
                    return;
                }
                throw new Exception("Unavailable source replaced a table.");
            }

            // Public API alone: the donor name survives a successful transfer.
            using (var db = Open())
            {
                using (var tx = db.GetTransaction())
                {
                    tx.SynchronizeTables("orders", "incoming");
                    tx.RestoreTableFromTheOtherFile("orders", "incoming", true);
                    tx.Commit();
                }
                Check(!File.Exists(src));
                Refuse(db);
                Check(Read(db, "live") == 93 && Read(db, "orders") == 71);
            }
            var saved = Files(root);
            using (var db = Open())
            {
                Refuse(db);
                if (strict) Refuse(db, "unused");
            }
            Unchanged(root, saved);
            using (var db = Open())
            {
                Check(Read(db, "live") == 93 && Read(db, "orders") == 71);
                if (!strict)
                {
                    // Ordinary lookup still initializes absent files after a restart.
                    using (var read = db.GetTransaction())
                        Check(read.Count("incoming") == 0 && File.Exists(src));
                    Refuse(db);
                    Check(Read(db, "live") == 93);
                }
                db.Scheme.DeleteTable("incoming");
                using (var aborted = db.GetTransaction())
                {
                    aborted.Insert("incoming", 1, 101);
                    aborted.Rollback();
                }
                src = db.Scheme.GetTablePathFromTableName("incoming");
                Refuse(db);
                Check(Read(db, "live") == 93);
                Put(db, "incoming", 55);
                src = db.Scheme.GetTablePathFromTableName("incoming");
            }
            foreach (var suffix in new[] { "", ".rol", ".rhp" })
            {
                File.Move(src + suffix, src + ".saved");
                saved = Files(root);
                using (var db = Open()) Refuse(db);
                Unchanged(root, saved);
                File.Move(src + ".saved", src + suffix);
            }

            // Inspect the committed image without making any writes to the source.
            byte[] image = File.ReadAllBytes(src);
            byte[] undo = new byte[74];
            undo[0] = 1;
            undo[9] = 64;
            image.AsSpan(0, 64).CopyTo(undo.AsSpan(10));
            image[1] = 7;
            File.WriteAllBytes(src, image);
            File.WriteAllBytes(src + ".rol", undo);
            foreach (byte end in new byte[] { 0, 73 })
            {
                File.WriteAllBytes(src + ".rhp", new byte[] { 128, 0, 0, 0, 0, 0, 0, end });
                saved = Files(root);
                using (var db = Open()) Refuse(db);
                Unchanged(root, saved);
            }
            File.WriteAllBytes(src + ".rhp", new byte[] { 128, 0, 0, 0, 0, 0, 0, 74 });
            using (var db = Open()) db.Scheme.RenameTable("incoming", "live");
            Check(File.ReadAllBytes(src).AsSpan().SequenceEqual(image) && !File.Exists(dst));
            Check(File.ReadAllBytes(src + ".rhp")[7] == 74);
            using (var db = Open())
            {
                Check(Read(db, "live") == 55 && !db.Scheme.IfUserTableExists("incoming"));
                // Zero records are valid when the application committed an empty tree.
                using (var tx = db.GetTransaction())
                {
                    tx.RemoveAllKeys("incoming", true);
                    tx.Commit();
                }
                db.Scheme.RenameTable("incoming", "live");
            }
            using (var db = Open())
            using (var tx = db.GetTransaction())
                Check(!db.Scheme.IfUserTableExists("incoming") && tx.Count("live") == 0 &&
                      tx.Select<int, int>("orders", 1).Value == 71);
        }
    }

    private static void WindowsFileSet(string root)
    {
        // No user tables, then only memory tables, then two names with a common UTF-8 prefix.
        string empty = Path.Combine(root, "empty");
        var memory = new Dictionary<string, string> { ["cache*"] = "" };
        var clean = new VerifiedDiskPlacement(empty, memory);
        using (var seed = clean.Open(empty, memory)) { }
        clean.Register();
        byte[] emptySet, named;
        using (var db = clean.OpenRegistered(empty, memory))
        {
            emptySet = Capture(db);
            Put(db, "cache/a", 1);
            Check(emptySet.AsSpan().SequenceEqual(Capture(db)));
        }
        using (var db = clean.OpenPinned(empty, memory, emptySet))
        {
            Put(db, "заказы", 7);
            Put(db, "заказы/1", 8);
            named = Capture(db);
        }
        Check(!named.AsSpan().SequenceEqual(emptySet));
        using (var db = clean.OpenPinned(empty, memory, named))
            Check(Read(db, "заказы") == 7 && Read(db, "заказы/1") == 8);

        string main = Path.Combine(root, "main"), other = Path.Combine(root, "alt");
        var rules = new Dictionary<string, string> { ["b"] = other, ["temp*"] = "" };
        var placement = new VerifiedDiskPlacement(main, rules);
        string a, b;
        using (var seed = placement.Open(main, rules))
        {
            Put(seed, "a", 11);
            Put(seed, "b", 12);
            Put(seed, "temp", 13);
            a = seed.Scheme.GetTablePathFromTableName("a");
            b = seed.Scheme.GetTablePathFromTableName("b");
            Expect<InvalidOperationException>(() => VerifiedDiskPlacement.CaptureWindowsFileSet(seed));
        }
        placement.Register();
        byte[] Capture(DBreezeEngine db) => VerifiedDiskPlacement.CaptureWindowsFileSet(db);
        DBreezeEngine Open(byte[] expected) => placement.OpenPinned(main, rules, expected);
        void Refuse(byte[] expected)
        {
            try { Open(expected).Dispose(); }
            catch (DBreezeException e) when (e.GetBaseException() is InvalidDataException) { return; }
            throw new Exception("Unexpected Windows file set accepted.");
        }
        byte[] reference;
        using (var db = placement.OpenRegistered(main, rules))
        {
            reference = Capture(db);
            Check(reference.Length == 57 && reference[0] == 1);
            Put(db, "a", 21);
            Put(db, "temp2", 22);
            Check(reference.AsSpan().SequenceEqual(Capture(db)));
        }
        using (var db = Open(reference))
        {
            Check(Read(db, "a") == 21 && Read(db, "b") == 12);
            Put(db, "b", 32);
            Check(reference.AsSpan().SequenceEqual(Capture(db)));
        }
        Expect<ArgumentNullException>(() => Open(null!).Dispose());
        Refuse(Array.Empty<byte>());
        Refuse(reference[..^1]);
        var invalid = (byte[])reference.Clone();
        invalid[0]++;
        Refuse(invalid);
        invalid = (byte[])reference.Clone();
        invalid[^1]++;
        Refuse(invalid);

        // A byte-identical copy has the right path, size and contents but a new id.
        string schema = Path.Combine(main, "_DBreezeSchema");
        string journal = Path.Combine(main, "_DBreezeTranJrnl");
        WriteDecision(main);
        foreach (var file in new[] { schema, a, b })
        {
            File.Move(file, file + ".kept");
            File.Copy(file + ".kept", file);
            var prior = Files(root);
            using (File.Open(journal, FileMode.Open, FileAccess.Read, FileShare.None))
                Refuse(reference);
            Refuse(reference);
            Unchanged(root, prior);
            File.Move(file, file + ".copy");
            File.Move(file + ".kept", file);
        }
        using (var db = Open(reference))
        {
            Check(Read(db, "a") == 21 && Read(db, "b") == 32);
            Check(reference.AsSpan().SequenceEqual(Capture(db)));
            db.Scheme.RenameTable("a", "moved");
        }
        Refuse(reference);
        using (var db = placement.OpenRegistered(main, rules))
        {
            Check(Read(db, "moved") == 21);
            db.Scheme.RenameTable("moved", "a");
            Check(reference.AsSpan().SequenceEqual(Capture(db)));
            Put(db, "added", 66);
        }
        Refuse(reference);
        using (var db = placement.OpenRegistered(main, rules))
        {
            db.Scheme.DeleteTable("added");
            Check(reference.AsSpan().SequenceEqual(Capture(db)));
            db.Scheme.DeleteTable("a");
        }
        Refuse(reference);
        using (var db = placement.OpenRegistered(main, rules))
        {
            Put(db, "a", 99);
            byte[] updated = Capture(db);
            Check(!reference.AsSpan().SequenceEqual(updated));
            reference = updated;
        }
        using (var db = Open(reference))
            Check(Read(db, "a") == 99 && Read(db, "b") == 32);
    }

    private static void WindowsRollbackFiles(string root)
    {
        string main = Path.Combine(root, "main"), other = Path.Combine(root, "other");
        var rules = new Dictionary<string, string> { ["b"] = other, ["temp*"] = "" };
        var placement = new VerifiedDiskPlacement(main, rules);
        string a, b;
        using (var seed = placement.Open(main, rules))
        {
            Put(seed, "a", 71);
            Put(seed, "b", 32);
            a = seed.Scheme.GetTablePathFromTableName("a");
            b = seed.Scheme.GetTablePathFromTableName("b");
            Expect<InvalidOperationException>(() => VerifiedDiskPlacement.CaptureWindowsFileSetWithRollback(seed));
        }
        placement.Register();
        byte[] Capture(DBreezeEngine db) => VerifiedDiskPlacement.CaptureWindowsFileSetWithRollback(db);
        DBreezeEngine Open(byte[] expected) => placement.OpenPinned(main, rules, expected);
        void Refuse(byte[] expected)
        {
            try { Open(expected).Dispose(); }
            catch (DBreezeException e) when (e.GetBaseException() is InvalidDataException) { return; }
            throw new Exception("Accepted a different rollback file");
        }
        byte[] baseline, legacy;
        using (var db = placement.OpenRegistered(main, rules))
        {
            legacy = VerifiedDiskPlacement.CaptureWindowsFileSet(db);
            baseline = Capture(db);
            Check(baseline.Length == 105 && baseline[0] == 2);
            Put(db, "temp2", 8);
            Check(db.Scheme.GetTablePathFromTableName("temp2") == "MEMORY");
            Check(baseline.AsSpan().SequenceEqual(Capture(db)));
        }
        Expect<ArgumentNullException>(() => VerifiedDiskPlacement.CaptureWindowsFileSetWithRollback(null!));
        using (var db = Open(legacy)) Check(Read(db, "a") == 71);
        Refuse(baseline[..^1]);
        var invalid = (byte[])baseline.Clone();
        invalid[0] = 1;
        Refuse(invalid);
        invalid = (byte[])baseline.Clone();
        invalid[^1]++;
        Refuse(invalid);

        string schema = Path.Combine(main, "_DBreezeSchema");
        string journal = Path.Combine(main, "_DBreezeTranJrnl");
        WriteDecision(main);
        foreach (string table in new[] { schema, a, b })
        foreach (string suffix in new[] { "", ".rol", ".rhp" })
        {
            string file = table + suffix;
            File.Move(file, file + ".saved");
            File.Copy(file + ".saved", file);
            var prior = Files(root);
            using (File.Open(journal, FileMode.Open, FileAccess.Read, FileShare.None))
                Refuse(baseline);
            Refuse(baseline);
            Unchanged(root, prior);
            File.Move(file, file + ".copy");
            File.Move(file + ".saved", file);
        }

        // Successful recovery and automatic recycling must leave the approval valid.
        foreach (string table in new[] { schema, a, b })
        {
            using (var log = File.OpenWrite(table + ".rol"))
                log.SetLength(150000);
            File.WriteAllBytes(table + ".rhp", new byte[] { 128, 0, 0, 0, 0, 0, 0, 0 });
        }
        using (var db = Open(baseline))
        {
            Check(Read(db, "a") == 71 && Read(db, "b") == 32);
            Check(baseline.AsSpan().SequenceEqual(Capture(db)));
        }
        foreach (string table in new[] { schema, a, b })
            Check(new FileInfo(table + ".rol").Length == 0);

        using (var db = Open(baseline))
        {
            using var tx = db.GetTransaction();
            tx.SynchronizeTables("a", "b");
            tx.Insert("a", 1, 72);
            tx.Insert("b", 1, 33);
            tx.Commit();
        }
        using (var db = Open(baseline))
        {
            Check(Read(db, "a") == 72 && Read(db, "b") == 33);
            Check(baseline.AsSpan().SequenceEqual(Capture(db)));
            Check(legacy.AsSpan().SequenceEqual(VerifiedDiskPlacement.CaptureWindowsFileSet(db)));
        }
    }

    private static void CreateRegistered(string root)
    {
        string main = Path.Combine(root, "new");
        string data = Path.Combine(root, "orders");
        var rules = new Dictionary<string, string> { ["orders"] = data, ["cache"] = "" };
        var placement = new VerifiedDiskPlacement(main, rules);
        placement.CreateRegistered();
        Check(!Directory.Exists(data) && Directory.GetFiles(main).Length == 6);

        // A wrong first open must fail even before a user table exists.
        Expect<DBreezeException>(() => new DBreezeEngine(main).Dispose());
        Expect<IOException>(() => placement.CreateRegistered());
        using (var db = placement.OpenRegistered(main, rules))
        {
            Put(db, "orders", 71);
            Put(db, "side", 31);
            Put(db, "cache", 5);
        }
        Expect<IOException>(() => new VerifiedDiskPlacement(main, []).CreateRegistered());
        using (var db = placement.OpenRegistered(main, rules))
        {
            Check(Read(db, "orders") == 71 && Read(db, "side") == 31);
            using var tx = db.GetTransaction();
            Check(tx.Count("cache") == 0);
        }

        string empty = Directory.CreateDirectory(Path.Combine(root, "empty")).FullName;
        Expect<IOException>(() => new VerifiedDiskPlacement(empty, []).CreateRegistered());
        Check(!Directory.EnumerateFileSystemEntries(empty).Any());
        string other = Path.Combine(root, "other");
        using (var db = new DBreezeEngine(other)) Put(db, "orders", 51);
        Expect<IOException>(() => new VerifiedDiskPlacement(other, rules).CreateRegistered());
        using (var db = new DBreezeEngine(other)) Check(Read(db, "orders") == 51);

        string shared = Path.Combine(root, "race");
        var a = new VerifiedDiskPlacement(shared, rules);
        var b = new VerifiedDiskPlacement(shared, []);
        bool TryCreate(VerifiedDiskPlacement target)
        {
            try { target.CreateRegistered(); return true; }
            catch (IOException) { return false; }
        }
        bool first = false, second = false;
        Parallel.Invoke(() => first = TryCreate(a), () => second = TryCreate(b));
        Check(first != second);
        using var winner = first ? a.OpenRegistered(shared, rules) : b.OpenRegistered(shared, []);
        Check(!Directory.EnumerateDirectories(root, ".dbreeze-*").Any());
    }

    private static void LiveWindowsFiles(string root)
    {
        var main = Path.Combine(root, "db");
        var rules = new Dictionary<string, string> { ["*"] = Path.Combine(root, "data") };
        var placement = new VerifiedDiskPlacement(main, rules);
        string file;
        using (var seed = placement.Open(main, rules))
        {
            Put(seed, "a", 71);
            Put(seed, "b", 81);
            file = seed.Scheme.GetTablePathFromTableName("a");
        }
        placement.Register();
        byte[] Capture(DBreezeEngine db) => VerifiedDiskPlacement.CaptureWindowsFileSetWithRollback(db);
        DBreezeEngine Open(byte[] ids) => placement.OpenPinned(main, rules, ids);
        byte[] reference;
        using (var db = placement.OpenRegistered(main, rules))
            reference = Capture(db);

        static void Refuse(Action action)
        {
            try { action(); }
            catch (Exception ex) when (ex.GetBaseException() is InvalidDataException) { return; }
            throw new Exception("Accepted a file replaced after OpenPinned.");
        }

        // Even a byte-identical copy has a different identity. The check must
        // run before touching the files or committing a change to the schema.
        foreach (var suffix in new[] { "", ".rol", ".rhp" })
        {
            using var db = Open(reference);
            string path = file + suffix;
            File.Move(path, path + ".kept");
            File.Copy(path + ".kept", path);
            byte[] copy = File.ReadAllBytes(path);
            Refuse(() => Read(db, "a"));
            Refuse(() => Put(db, "a", 92));
            Refuse(() => db.Scheme.RenameTable("b", "a"));
            Refuse(() => db.Scheme.RenameTable("a", "moved"));
            Refuse(() => db.Scheme.DeleteTable("a"));
            Refuse(() => Capture(db));
            Check(db.Scheme.IfUserTableExists("a") && db.Scheme.IfUserTableExists("b"));
            Check(!db.Scheme.IfUserTableExists("moved"));
            Check(copy.AsSpan().SequenceEqual(File.ReadAllBytes(path)));
            File.Move(path, path + ".copy");
            File.Move(path + ".kept", path);
            Check(Read(db, "a") == 71 && Read(db, "b") == 81);
        }

        // Changes explicitly made through the engine advance its live
        // identities. Only the application can save a new startup reference.
        using (var db = Open(reference))
        {
            using (var tx = db.GetTransaction())
            {
                tx.RemoveAllKeys("a", true);
                tx.Insert("a", 1, 72);
                tx.Commit();
            }
            Check(Read(db, "a") == 72);
            Check(!reference.AsSpan().SequenceEqual(Capture(db)));
            using (var tx = db.GetTransaction())
            {
                tx.SynchronizeTables("a", "b");
                tx.RestoreTableFromTheOtherFile("a", "b", true);
                tx.Commit();
            }
            // The donor name is still in the schema. A later occupant is
            // not our file, even if the caller now requests a v1 reference.
            string donor = db.Scheme.GetTablePathFromTableName("b");
            File.Move(file + ".copy", donor);
            try
            {
                _ = VerifiedDiskPlacement.CaptureWindowsFileSet(db);
                throw new Exception("Captured a later occupant of the donor path.");
            }
            catch (Exception ex) when (ex.GetBaseException() is FileNotFoundException) { }
            File.Move(donor, file + ".copy");
            Put(db, "b", 82);
            db.Scheme.RenameTable("b", "moved");
            Check(Read(db, "a") == 81 && Read(db, "moved") == 82);
            reference = Capture(db);
        }
        using (var db = Open(reference))
        {
            Check(Read(db, "a") == 81 && Read(db, "moved") == 82);
            db.Scheme.DeleteTable("moved");
        }
    }

    private static void NewWindowsFiles(string root)
    {
        foreach (bool rollback in new[] { false, true })
        {
            string main = Path.Combine(root, rollback ? "v2" : "v1");
            var rules = new Dictionary<string, string> { ["cache*"] = "", ["*"] = main + "-data" };
            var placement = new VerifiedDiskPlacement(main, rules);
            placement.CreateRegistered();
            byte[] Capture(DBreezeEngine db) => rollback
                ? VerifiedDiskPlacement.CaptureWindowsFileSetWithRollback(db)
                : VerifiedDiskPlacement.CaptureWindowsFileSet(db);
            byte[] reference;
            using (var db = placement.OpenRegistered(main, rules))
                reference = Capture(db);

            using (var db = placement.OpenPinned(main, rules, reference))
            {
                Put(db, "cache1", 31);
                Put(db, "draft", 71);
                Check(Read(db, "cache1") == 31);
                db.Scheme.RenameTable("draft", "orders");
                string file = db.Scheme.GetTablePathFromTableName("orders");

                // No recapture yet. The creation handles are the only evidence
                // of which files belong to this session.
                foreach (string suffix in rollback ? new[] { "", ".rol", ".rhp" } : new[] { "" })
                {
                    string path = file + suffix;
                    File.Move(path, path + ".kept");
                    File.Copy(path + ".kept", path);
                    try
                    {
                        Read(db, "orders");
                        throw new Exception("Accepted a copy of a newly created table file.");
                    }
                    catch (Exception ex) when (ex.GetBaseException() is InvalidDataException) { }
                    Expect<InvalidDataException>(() => Capture(db));
                    File.Move(path, path + ".copy");
                    File.Move(path + ".kept", path);
                }

                Check(Read(db, "orders") == 71);
                Put(db, "previous", 81);
                db.Scheme.RenameTable("orders", "previous");
                Check(Read(db, "previous") == 71);
                db.Scheme.DeleteTable("previous");
                Put(db, "previous", 92);
                reference = Capture(db);
            }

            using var again = placement.OpenPinned(main, rules, reference);
            Check(Read(again, "previous") == 92);
        }
    }

    private static void SchemaRollbackCleanup(string root)
    {
        const int limit = 131072;
        string main = Path.Combine(root, "db");
        var rules = new Dictionary<string, string> { ["b"] = Path.Combine(root, "other") };
        var placement = new VerifiedDiskPlacement(main, rules);
        var wrong = new VerifiedDiskPlacement(main, []);
        string schema = Path.Combine(main, "_DBreezeSchema");
        string a, b;
        using (var db = placement.Open(main, rules))
        {
            Put(db, "a", 71);
            Put(db, "b", 81);
            a = db.Scheme.GetTablePathFromTableName("a");
            b = db.Scheme.GetTablePathFromTableName("b");
        }
        placement.Register();
        byte[] reference;
        using (var db = placement.OpenRegistered(main, rules))
            reference = VerifiedDiskPlacement.CaptureWindowsFileSetWithRollback(db);

        static void Grow(string file)
        {
            using var log = File.OpenWrite(file + ".rol");
            log.SetLength(limit);
            log.Position = limit - 1;
            log.WriteByte(47);
        }

        Grow(schema);
        var before = Files(root);
        Expect<DBreezeException>(() => wrong.Open(main, []).Dispose());
        Expect<DBreezeException>(() => wrong.OpenRegistered(main, []).Dispose());
        Expect<InvalidOperationException>(() => placement.Register());
        Expect<InvalidOperationException>(() => wrong.Unregister());
        var invalid = (byte[])reference.Clone();
        invalid[^1]++;
        Expect<DBreezeException>(() => placement.OpenPinned(main, rules, invalid).Dispose());
        Unchanged(root, before);

        // A registered application can alternate ordinary and pinned opens.
        // None of these should replace the files named by the external reference.
        foreach (bool strict in new[] { true, false })
        {
            foreach (string file in new[] { schema, a, b })
                Grow(file);
            using (var db = strict ? placement.OpenRegistered(main, rules) : placement.Open(main, rules))
                Check(Read(db, "a") == 71 && Read(db, "b") == 81);
            foreach (string file in new[] { schema, a, b })
                Check(new FileInfo(file + ".rol").Length == 0);
            using var check = placement.OpenPinned(main, rules, reference);
            Check(Read(check, "a") == 71 && Read(check, "b") == 81);
        }
    }

    private static void RegisteredJournal(string main)
    {
        var placement = new VerifiedDiskPlacement(main, []);
        string journal = Path.Combine(main, "_DBreezeTranJrnl");
        const int limit = 10 * 1024 * 1024;
        using (var seed = placement.Open(main, []))
        using (var tx = seed.GetTransaction())
        {
            tx.SynchronizeTables("a", "b");
            tx.Insert("a", 1, 71);
            tx.Insert("b", 1, 31);
            tx.Commit();
        }
        placement.Register();
        void Resize(string name, int length)
        {
            using var stream = File.Open(name, FileMode.Open, FileAccess.Write, FileShare.None);
            stream.SetLength(length);
        }
        // Padding an empty journal simulates the unused tail after removing
        // decisions. Keep it through the limit, compact only beyond it.
        foreach (int size in new[] { limit, limit + 1 })
        {
            Resize(journal, size);
            Resize(journal + ".rol", 150000);
            using (var db = placement.OpenRegistered(main, []))
            using (var tx = db.GetTransaction())
            {
                Check(tx.Select<int, int>("a", 1).Value == 71);
                Check(tx.Select<int, int>("b", 1).Value == 31);
            }
            Check(new FileInfo(journal).Length == (size == limit ? size : 64));
            Check(new FileInfo(journal + ".rol").Length == 0);
            Check(File.Exists(journal + ".rhp"));
        }

        // Both normal and required local opens must still be able to commit.
        using (var db = placement.Open(main, []))
        using (var tx = db.GetTransaction())
        {
            tx.SynchronizeTables("a", "b");
            tx.Insert("a", 1, 92);
            tx.Insert("b", 1, 47);
            tx.Commit();
        }
        using (var db = placement.OpenRegistered(main, []))
        using (var tx = db.GetTransaction())
        {
            Check(tx.Select<int, int>("a", 1).Value == 92);
            Check(tx.Select<int, int>("b", 1).Value == 47);
        }
        File.Delete(journal + ".rol");
        Expect<DBreezeException>(() => placement.OpenRegistered(main, []).Dispose());
        Check(!File.Exists(journal + ".rol"));
    }

    private static void WindowsJournalFiles(string main)
    {
        var placement = new VerifiedDiskPlacement(main, []);
        byte[] Capture(DBreezeEngine db) => VerifiedDiskPlacement.CaptureWindowsFileSetWithJournal(db);
        DBreezeEngine Open(byte[] reference) => placement.OpenPinned(main, [], reference);
        void Refuse(byte[] reference)
        {
            try { Open(reference).Dispose(); }
            catch (DBreezeException e) when (e.GetBaseException() is InvalidDataException) { return; }
            throw new Exception("Unexpected system files accepted.");
        }

        using (var seed = placement.Open(main, []))
        {
            Put(seed, "a", 71);
            Put(seed, "b", 31);
            Expect<InvalidOperationException>(() => Capture(seed));
        }
        placement.Register();
        byte[] first, second, current;
        using (var db = placement.OpenRegistered(main, []))
        {
            first = VerifiedDiskPlacement.CaptureWindowsFileSet(db);
            second = VerifiedDiskPlacement.CaptureWindowsFileSetWithRollback(db);
            current = Capture(db);
        }
        Check(first.Length == 57 && second.Length == 105 && current.Length == 177 && current[0] == 3);
        Check(current.AsSpan(1, 72).SequenceEqual(second.AsSpan(1, 72)));
        Check(current.AsSpan(145).SequenceEqual(second.AsSpan(73)));
        Expect<ArgumentNullException>(() => Capture(null!));
        Refuse([]);
        Refuse(current[..^1]);
        foreach (int i in new[] { 0, 1, 25, 49, 73, 97, 121, 145 })
        {
            var changed = (byte[])current.Clone();
            changed[i] ^= 1;
            Refuse(changed);
        }

        string journal = Path.Combine(main, "_DBreezeTranJrnl");
        foreach (string prefix in new[] { journal, Path.Combine(main, "_DBreezeSchema") })
        foreach (string suffix in new[] { "", ".rol", ".rhp" })
        {
            string file = prefix + suffix;
            void Replace()
            {
                File.Move(file, file + ".kept");
                File.Copy(file + ".kept", file);
            }
            void Restore()
            {
                File.Delete(file);
                File.Move(file + ".kept", file);
            }
            Replace();
            var before = Files(main);
            Refuse(current);
            Unchanged(main, before);
            Restore();
            if (Hook == null) continue;
            bool swapped = false;
            Hook.SetValue(null, (Action<string>)(point =>
            {
                if (point != "placement.system-files-checked" || swapped) return;
                Replace();
                swapped = true;
            }));
            try { Refuse(current); }
            finally { Hook.SetValue(null, null); }
            Check(swapped);
            Restore();
        }

        using (var f = File.Open(journal, FileMode.Open, FileAccess.Write)) f.SetLength(10485761);
        using (var db = Open(current))
        using (var tx = db.GetTransaction())
        {
            tx.SynchronizeTables("a", "b");
            tx.Insert("a", 1, 92);
            tx.Insert("b", 1, 47);
            tx.Commit();
        }
        foreach (byte[] reference in new[] { first, second, current })
        using (var db = Open(reference))
        {
            Check(Read(db, "a") == 92 && Read(db, "b") == 47);
            Check(Capture(db).AsSpan().SequenceEqual(current));
        }
    }

    private static void RegistrationFiles(string root)
    {
        string main = Path.Combine(root, "main"), old = Path.Combine(root, "old");
        string moved = Path.Combine(root, "moved");
        Dictionary<string, string> Rules(string data) => new()
        {
            ["cache*"] = "", ["orders*"] = data, ["*"] = main
        };
        var original = new VerifiedDiskPlacement(main, Rules(old));
        var target = new VerifiedDiskPlacement(main, Rules(moved));
        string source;
        using (var seed = original.Open(main, Rules(old)))
        {
            Put(seed, "cache/a", 11);
            Put(seed, "items", 31);
            Put(seed, "orders/я", 71);
            source = seed.Scheme.GetTablePathFromTableName("orders/я");
        }

        void Reject<T>(Action attempt) where T : Exception
        {
            var before = Files(root);
            Expect<T>(attempt);
            Unchanged(root, before);
        }
        Reject<IOException>(() => target.Register());
        Check(!Directory.Exists(moved));
        original.Register();

        void Move() => target.ReplaceRegistration(original);
        Reject<IOException>(Move);
        Check(!Directory.Exists(moved));
        Directory.CreateDirectory(moved);
        string file = Path.Combine(moved, Path.GetFileName(source));
        File.WriteAllBytes(file, new byte[63]);
        Reject<InvalidDataException>(Move);
        File.Copy(source, file, true);
        Reject<FileNotFoundException>(Move);
        File.Copy(source + ".rol", file + ".rol");
        Reject<FileNotFoundException>(Move);
        File.WriteAllBytes(file + ".rhp", [128]);
        Reject<EndOfStreamException>(Move);
        File.WriteAllBytes(file + ".rhp", [128, 0, 0, 0, 0, 0, 0, 1]);
        Reject<InvalidOperationException>(Move);
        using (var db = original.OpenRegistered(main, Rules(old)))
            Check(Read(db, "orders/я") == 71);

        File.Copy(source + ".rhp", file + ".rhp", true);
        Directory.Move(old, old + "-offline");
        Move();
        using (var db = target.OpenRegistered(main, Rules(moved)))
            Check(Read(db, "orders/я") == 71 && Read(db, "items") == 31);
        Directory.Move(moved, moved + "-offline");
        target.Unregister();
        Check(!Directory.Exists(old) && !Directory.Exists(moved));
    }

    private static void RegistrationCopy(string root)
    {
        static void CloneFiles(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (string file in Directory.GetFiles(from))
                File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        }

        string main = Path.Combine(root, "main"), next = Path.Combine(root, "clone");
        string data = Path.Combine(root, "data"), other = Path.Combine(root, "other");
        Dictionary<string, string> Rules(string path) => new() { ["cache*"] = "", ["ord*"] = path };
        var source = new VerifiedDiskPlacement(main, Rules(data));
        var target = new VerifiedDiskPlacement(next, Rules(other));
        string name;
        using (var seed = source.Open(main, Rules(data)))
        {
            Put(seed, "cache/a", 1);
            Put(seed, "items", 31);
            Put(seed, "orders/я", 71);
            using var tx = seed.GetTransaction();
            tx.Insert("orders/я", 2, new byte[131073]);
            tx.Commit();
            name = Path.GetFileName(seed.Scheme.GetTablePathFromTableName("orders/я"));
        }
        source.Register();
        CloneFiles(main, next);
        CloneFiles(data, other);
        string file = Path.Combine(other, name);
        void Reject(Action attempt)
        {
            var before = Files(root);
            Expect<InvalidDataException>(attempt);
            Unchanged(root, before);
        }
        void Register() => target.RegisterCopyOf(source);
        foreach (var path in new[] { file, file + ".rol", Path.Combine(next, "_DBreezeSchema"),
            Path.Combine(next, "_DBreezeTranJrnl") })
        {
            byte[] saved = File.ReadAllBytes(path);
            byte[] changed = saved.Length == 0 ? new byte[1] : (byte[])saved.Clone();
            changed[^1] ^= 1;
            File.WriteAllBytes(path, changed);
            Reject(Register);
            File.WriteAllBytes(path, saved);
        }
        // Check a difference precisely at the first byte of a later block.
        var payload = File.ReadAllBytes(file);
        payload[65536] ^= 1;
        File.WriteAllBytes(file, payload);
        Reject(Register);
        File.Copy(Path.Combine(data, name), file, true);

        var temporary = new VerifiedDiskPlacement(next, new Dictionary<string, string>
        {
            ["cache*"] = "", ["ord*"] = ""
        });
        Reject(() => temporary.RegisterCopyOf(source));
        var persistent = new VerifiedDiskPlacement(next, new Dictionary<string, string> { ["ord*"] = other });
        Reject(() => persistent.RegisterCopyOf(source));
        Expect<InvalidOperationException>(() => target.RegisterCopyOf(new VerifiedDiskPlacement(main, [])));

        var original = Files(main);
        var originalOrders = Files(data);
        Register();
        Unchanged(main, original);
        Unchanged(data, originalOrders);
        using (var db = target.OpenRegistered(next, Rules(other)))
        {
            Check(Read(db, "orders/я") == 71 && Read(db, "items") == 31);
            Put(db, "orders/я", 92);
        }
        using (var db = source.OpenRegistered(main, Rules(data)))
            Check(Read(db, "orders/я") == 71);

        // A legacy database has no registration yet. Moving one table can
        // leave the schema in place. The former directory must still match.
        source.Unregister();
        var sameMain = new VerifiedDiskPlacement(main, Rules(other));
        Reject(() => sameMain.RegisterCopyOf(source));
        foreach (var path in Directory.GetFiles(data))
            File.Copy(path, Path.Combine(other, Path.GetFileName(path)), true);
        sameMain.RegisterCopyOf(source);
        using var moved = sameMain.OpenRegistered(main, Rules(other));
        Check(Read(moved, "orders/я") == 71);
    }

    private static void OpenFileLinks(string root)
    {
        string main = Path.Combine(root, "main"), alt = Path.Combine(root, "tables");
        var rules = new Dictionary<string, string> { ["orders"] = alt };
        var placement = new VerifiedDiskPlacement(main, rules);
        placement.CreateRegistered();
        DBreezeEngine Open() => placement.OpenRegistered(main, rules);
        string file;
        byte[] reference;
        using (var seed = Open())
        {
            Put(seed, "orders", 71);
            file = seed.Scheme.GetTablePathFromTableName("orders");
            reference = VerifiedDiskPlacement.CaptureWindowsFileSetWithSystemTables(seed);
        }
        DBreezeEngine Pinned() => placement.OpenPinned(main, rules, reference);
        void Shared(string path, Action action)
        {
            string link = Path.Combine(root, "other");
            if (!CreateHardLinkW(link, path, IntPtr.Zero))
                throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastPInvokeError());
            try
            {
                var before = Files(root);
                try { action(); throw new Exception("Opened a shared DBreeze file."); }
                catch (Exception ex) when (ex.GetBaseException() is InvalidDataException) { }
                Unchanged(root, before);
            }
            finally { File.Delete(link); }
        }
        foreach (string path in Directory.GetFiles(main))
        {
            Shared(path, () => { using var db = Open(); });
            Shared(path, () => { using var db = Pinned(); });
        }
        foreach (string suffix in new[] { "", ".rol", ".rhp" })
        {
            Shared(file + suffix, () => { using var db = Open(); Put(db, "orders", 92); });
            Shared(file + suffix, () => { using var db = Pinned(); });
            Shared(file + suffix, () =>
            {
                using var db = Open();
                VerifiedDiskPlacement.CaptureWindowsFileSetWithSystemTables(db);
            });
        }
        using var check = Pinned();
        Check(Read(check, "orders") == 71);
    }

    private static void RegistrationFileLinks(string root)
    {
        string main = Path.Combine(root, "main"), data = Path.Combine(root, "data");
        string moved = Directory.CreateDirectory(Path.Combine(root, "moved")).FullName;
        Dictionary<string, string> Rules(string path) => new() { ["orders"] = path, ["cache"] = "" };
        var first = new VerifiedDiskPlacement(main, Rules(data));
        var target = new VerifiedDiskPlacement(main, Rules(moved));
        string original;
        using (var db = first.Open(main, Rules(data)))
        {
            Put(db, "orders", 71);
            Put(db, "cache", 11);
            original = db.Scheme.GetTablePathFromTableName("orders");
        }

        void Shared(string path, Action operation)
        {
            string link = Path.Combine(root, "other");
            if (!CreateHardLinkW(link, path, IntPtr.Zero))
                throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastPInvokeError());
            try
            {
                var before = Files(root);
                Expect<InvalidDataException>(operation);
                Unchanged(root, before);
            }
            finally { File.Delete(link); }
        }

        foreach (string file in Directory.GetFiles(main))
            Shared(file, first.Register);
        string destination = Path.Combine(moved, Path.GetFileName(original));
        foreach (string suffix in new[] { "", ".rol", ".rhp" })
        {
            Shared(original + suffix, first.Register);
            File.Copy(original + suffix, destination + suffix);
        }

        first.Register();
        foreach (string suffix in new[] { "", ".rol", ".rhp" })
        {
            Shared(destination + suffix, () => target.ReplaceRegistration(first));
            Shared(Path.Combine(main, "_DBreezeSchema" + suffix), first.Unregister);
            Shared(Path.Combine(main, "_DBreezeTranJrnl" + suffix), first.Unregister);
        }
        target.ReplaceRegistration(first);
        using (var db = target.OpenRegistered(main, Rules(moved)))
            Check(Read(db, "orders") == 71);
        target.Unregister();
    }

    private static void CopyFileIdentity(string root)
    {
        static void CloneFiles(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (string file in Directory.GetFiles(from))
                File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        }

        string main = Path.Combine(root, "main"), next = Path.Combine(root, "other");
        string data = Path.Combine(root, "data"), moved = Path.Combine(root, "moved");
        Dictionary<string, string> Rules(string path) => new() { ["orders"] = path };
        var source = new VerifiedDiskPlacement(main, Rules(data));
        var target = new VerifiedDiskPlacement(next, Rules(moved));
        string original, items;
        using (var db = source.Open(main, Rules(data)))
        {
            Put(db, "orders", 71);
            Put(db, "items", 71);
            original = db.Scheme.GetTablePathFromTableName("orders");
            items = db.Scheme.GetTablePathFromTableName("items");
        }
        CloneFiles(main, next);
        CloneFiles(data, moved);
        string copy = Path.Combine(moved, Path.GetFileName(original));

        void Reject(VerifiedDiskPlacement destination)
        {
            var before = Files(root);
            Expect<InvalidDataException>(() => destination.RegisterCopyOf(source));
            Unchanged(root, before);
        }
        Reject(new VerifiedDiskPlacement(next, Rules(data)));

        byte[] snapshot = source.CaptureClosedFileSet();
        void Linked(string from, string to, VerifiedDiskPlacement destination, bool checkMove = false)
        {
            Check(File.ReadAllBytes(from).AsSpan().SequenceEqual(File.ReadAllBytes(to)));
            File.Move(to, to + ".separate");
            if (!CreateHardLinkW(to, from, IntPtr.Zero))
            {
                int error = System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
                File.Move(to + ".separate", to);
                if (error is 1 or 5 or 50 or 1314) return;
                throw new IOException("Cannot create test link, error " + error);
            }
            try
            {
                Reject(destination);
                if (checkMove)
                {
                    var before = Files(root);
                    Expect<InvalidDataException>(() => destination.RegisterMovedFileSet(source, snapshot));
                    Unchanged(root, before);
                }
            }
            finally
            {
                File.Delete(to);
                File.Move(to + ".separate", to);
            }
        }

        foreach (var suffix in new[] { "", ".rol", ".rhp" })
        {
            Linked(original + suffix, copy + suffix, target);
            Linked(Path.Combine(main, "_DBreezeSchema" + suffix),
                Path.Combine(next, "_DBreezeSchema" + suffix), target);
        }
        // Independent source and destination identities do not rule out
        // a third location sharing the destination's data or schema.
        string other = Path.Combine(root, "third");
        Directory.CreateDirectory(other);
        foreach (string file in new[] { copy, Path.Combine(next, "_DBreezeSchema") })
        foreach (string suffix in new[] { "", ".rol", ".rhp" })
        {
            string outside = Path.Combine(other, Path.GetFileName(file) + suffix);
            File.Copy(file + suffix, outside);
            Linked(outside, file + suffix, target, checkMove: true);
        }
        // A different table's marker can be byte-for-byte identical. The
        // unchanged table must participate even for a move within one database.
        Linked(items + ".rhp", copy + ".rhp", new VerifiedDiskPlacement(main, Rules(moved)));
        Linked(Path.Combine(next, Path.GetFileName(items)) + ".rhp", copy + ".rhp", target);

        target.RegisterCopyOf(source);
        using (var db = target.OpenRegistered(next, Rules(moved)))
            Put(db, "orders", 92);
        using var first = source.Open(main, Rules(data));
        Check(Read(first, "orders") == 71);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode,
        ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateHardLinkW(string file, string existing, IntPtr reserved);

    private static void WindowsSystemTables(string main)
    {
        var placement = new VerifiedDiskPlacement(main, []);
        placement.CreateRegistered();
        byte[] Capture(DBreezeEngine db) => VerifiedDiskPlacement.CaptureWindowsFileSetWithSystemTables(db);
        DBreezeEngine Open(byte[] ids) => placement.OpenPinned(main, [], ids);
        void Refuse(byte[] ids)
        {
            try { Open(ids).Dispose(); }
            catch (DBreezeException e) when (e.GetBaseException() is InvalidDataException or FileNotFoundException) { return; }
            throw new Exception("Unexpected resources or queue files accepted.");
        }

        byte[] current, previous;
        using (var db = placement.OpenRegistered(main, []))
        {
            Put(db, "orders", 71);
            db.Resources.Insert("edition", 71);
            previous = VerifiedDiskPlacement.CaptureWindowsFileSetWithJournal(db);
            current = Capture(db);
        }
        Check(current.Length == 321 && current[0] == 4);
        Check(current.AsSpan(1, 144).SequenceEqual(previous.AsSpan(1, 144)));
        Check(current.AsSpan(289).SequenceEqual(previous.AsSpan(145)));
        Refuse(current[..^1]);
        foreach (int i in new[] { 0, 1, 73, 145, 169, 193, 217, 241, 265, 289 })
        {
            byte[] wrong = (byte[])current.Clone();
            wrong[i] ^= 1;
            Refuse(wrong);
        }

        string queue = Path.Combine(main, "_DBreezeTextIndexer");
        string resources = Path.Combine(main, "_DBreezeResources");
        foreach (string prefix in new[] { queue, resources })
        foreach (string suffix in new[] { "", ".rol", ".rhp" })
        {
            string file = prefix + suffix;
            string saved = file + ".kept";
            File.Move(file, saved);
            Refuse(current);
            Check(!File.Exists(file));
            File.Copy(saved, file);
            var before = Files(main);
            Refuse(current);
            Unchanged(main, before);
            File.Delete(file);
            File.Move(saved, file);
            if (Hook == null) continue;
            bool swapped = false;
            Hook.SetValue(null, (Action<string>)(point =>
            {
                if (point != "placement.system-files-checked" || swapped) return;
                File.Move(file, saved);
                File.Copy(saved, file);
                swapped = true;
            }));
            try { Refuse(current); }
            finally { Hook.SetValue(null, null); }
            Check(swapped);
            File.Delete(file);
            File.Move(saved, file);
        }

        // Trigger both optional cleanup paths. Neither may replace an
        // approved file or invalidate the independent reference.
        using (var data = File.Open(queue, FileMode.Open, FileAccess.Write)) data.SetLength(100001);
        foreach (var file in new[] { queue, resources })
        {
            using var log = File.Open(file + ".rol", FileMode.Open, FileAccess.Write);
            log.SetLength(131072);
            File.WriteAllBytes(file + ".rhp", new byte[] { 128, 0, 0, 0, 0, 0, 0, 0 });
        }
        using (var db = Open(current))
        {
            Check(db.Resources.Select<int>("edition") == 71 && Read(db, "orders") == 71);
            Check(Capture(db).SequenceEqual(current));
        }
        Check(new FileInfo(queue).Length == 64);
        Check(new FileInfo(queue + ".rol").Length == 0 && new FileInfo(resources + ".rol").Length == 0);
        foreach (byte[] ids in new[] { current, previous, current })
        using (var db = Open(ids))
            Check(Capture(db).SequenceEqual(current) && db.Resources.Select<int>("edition") == 71);
    }

    private static void ClosedMove(string root)
    {
        foreach (bool registered in new[] { false, true })
        {
            string from = Path.Combine(root, "from" + registered);
            string to = Path.Combine(root, "to" + registered);
            string main = Path.Combine(from, "main");
            var rules = new Dictionary<string, string> { ["orders"] = Path.Combine(from, "alt"), ["cache"] = "" };
            var original = new VerifiedDiskPlacement(main, rules);
            using (var db = original.Open(main, rules))
            {
                db.Resources.Insert("edition", 71);
                Put(db, "orders", 92);
                Put(db, "cache", 89);
            }
            if (registered) original.Register();

            foreach (string name in new[] { "_DBreezeSchema", "_DBreezeTranJrnl" })
            {
                using var rollback = File.OpenWrite(Path.Combine(main, name + ".rol"));
                rollback.SetLength(131073);
                File.WriteAllBytes(Path.Combine(main, name + ".rhp"), [128, 0, 0, 0, 0, 0, 0, 0]);
            }
            var before = Files(from);
            byte[] snapshot = original.CaptureClosedFileSet();
            Check(snapshot.Length == 33 && snapshot.AsSpan().SequenceEqual(original.CaptureClosedFileSet()));
            Unchanged(from, before);

            Directory.Move(from, to);
            main = Path.Combine(to, "main");
            rules["orders"] = Path.Combine(to, "alt");
            var moved = new VerifiedDiskPlacement(main, rules);
            void Reject(VerifiedDiskPlacement source, byte[] input)
            {
                var files = Files(to);
                Expect<InvalidDataException>(() => moved.RegisterMovedFileSet(source, input));
                Unchanged(to, files);
                Check(!Directory.Exists(from));
            }
            Reject(original, snapshot[..^1]);
            var stale = (byte[])snapshot.Clone();
            stale[^1] ^= 1;
            Reject(original, stale);
            if (!registered) Reject(new VerifiedDiskPlacement(main, rules), snapshot);

            string file = Directory.GetFiles(rules["orders"]).Single(p => Path.GetExtension(p) == "");
            byte[] bytes = File.ReadAllBytes(file);
            bytes[^1] ^= 1;
            File.WriteAllBytes(file, bytes);
            Reject(original, snapshot);
            bytes[^1] ^= 1;
            File.WriteAllBytes(file, bytes);
            foreach (string name in new[] { "_DBreezeResources", "_DBreezeTextIndexer" })
            {
                string table = Path.Combine(main, name);
                string[] paths = [table, table + ".rol", table + ".rhp"];
                foreach (string path in paths) File.Move(path, path + ".held");
                Reject(original, snapshot);
                foreach (string path in paths) File.Move(path + ".held", path);
            }

            moved.RegisterMovedFileSet(original, snapshot);
            using var db2 = moved.OpenRegistered(main, rules);
            Check(Read(db2, "orders") == 92 && db2.Resources.Select<int>("edition") == 71);
            Check(!Directory.Exists(from));
        }

        string empty = Path.Combine(root, "empty"), dest = Path.Combine(root, "dest");
        var first = new VerifiedDiskPlacement(empty, []);
        first.CreateRegistered();
        byte[] manifest = first.CaptureClosedFileSet();
        Directory.Move(empty, dest);
        var relocated = new VerifiedDiskPlacement(dest, []);
        relocated.RegisterMovedFileSet(first, manifest);
        using var engine = relocated.OpenRegistered(dest, []);
        Put(engine, "orders", 101);
        Check(Read(engine, "orders") == 101);
    }

    private static void RegisteredAuxiliaryOpen(string main)
    {
        var placement = new VerifiedDiskPlacement(main, []);
        placement.CreateRegistered();
        using (var seed = placement.OpenRegistered(main, []))
        {
            seed.Resources.Insert("edition", 71);
            Put(seed, "a", 11);
            Put(seed, "b", 12);
        }
        // A refusal must leave even a pending two-table journal decision intact.
        WriteDecision(main);

        void Reject<T>() where T : Exception
        {
            var before = Files(main);
            try
            {
                using var unexpected = placement.OpenRegistered(main, []);
                throw new Exception("Incomplete auxiliary files were accepted.");
            }
            catch (Exception ex) when (ex.GetBaseException() is T) { }
            Unchanged(main, before);
        }

        foreach (string name in new[] { "_DBreezeResources", "_DBreezeTextIndexer" })
        {
            string table = Path.Combine(main, name);
            foreach (string part in new[] { table, table + ".rol", table + ".rhp" })
            {
                File.Move(part, part + ".held");
                try { Reject<FileNotFoundException>(); }
                finally { File.Move(part + ".held", part); }
            }

            string helper = table + ".rhp";
            byte[] saved = File.ReadAllBytes(helper);
            try
            {
                for (int length = 1; length < sizeof(long); length++)
                {
                    byte[] prefix = new byte[length];
                    prefix[0] = 128;
                    File.WriteAllBytes(helper, prefix);
                    Reject<InvalidDataException>();
                }
            }
            finally { File.WriteAllBytes(helper, saved); }

            byte[] data = File.ReadAllBytes(table);
            try
            {
                File.WriteAllBytes(table, Array.Empty<byte>());
                Reject<InvalidDataException>();
                File.WriteAllBytes(table, new byte[63]);
                Reject<InvalidDataException>();
            }
            finally { File.WriteAllBytes(table, data); }
        }

        using (var db = placement.OpenRegistered(main, []))
            Check(db.Resources.Select<int>("edition") == 71 && Read(db, "a") == 11 && Read(db, "b") == 12);

        string queueHelper = Path.Combine(main, "_DBreezeTextIndexer.rhp");
        File.WriteAllBytes(queueHelper, [128]);
        Reject<InvalidDataException>(); // Empty journal cannot complete the queue.
        WriteDecision(main, includesQueue: true);
        using (var db = placement.OpenRegistered(main, []))
            Check(db.Resources.Select<int>("edition") == 71 && Read(db, "a") == 11 && Read(db, "b") == 12);
        Check(File.ReadAllBytes(queueHelper).SequenceEqual(new byte[] { 128, 0, 0, 0, 0, 0, 0, 0 }));
    }

    private static void RegistrationAuxiliaryFiles(string root)
    {
        string main = Path.Combine(root, "main");
        var original = new VerifiedDiskPlacement(main, []);
        var next = new VerifiedDiskPlacement(main, [new("orders", main)]);
        using (var seed = original.Open(main, []))
        {
            seed.Resources.Insert("edition", 71);
            Put(seed, "orders", 92);
        }

        void Reject<T>(Action action) where T : Exception
        {
            var before = Files(root);
            Expect<T>(action);
            Unchanged(root, before);
        }
        foreach (string name in new[] { "_DBreezeResources", "_DBreezeTextIndexer" })
        {
            string table = Path.Combine(main, name);
            foreach (string file in new[] { table, table + ".rol", table + ".rhp" })
            {
                File.Move(file, file + ".held");
                Reject<FileNotFoundException>(original.Register);
                File.Move(file + ".held", file);
            }
            byte[] data = File.ReadAllBytes(table);
            File.WriteAllBytes(table, new byte[63]);
            Reject<InvalidDataException>(original.Register);
            File.WriteAllBytes(table, data);
        }
        original.Register();

        foreach (string name in new[] { "_DBreezeResources", "_DBreezeTextIndexer" })
        {
            string marker = Path.Combine(main, name + ".rhp");
            byte[] saved = File.ReadAllBytes(marker);
            File.WriteAllBytes(marker, [128]);
            Reject<EndOfStreamException>(() => next.ReplaceRegistration(original));
            File.WriteAllBytes(marker, [128, 0, 0, 0, 0, 0, 0, 74]);
            Reject<InvalidOperationException>(() => next.ReplaceRegistration(original));
            Reject<InvalidOperationException>(() => next.RegisterCopyOf(original));
            File.WriteAllBytes(marker, saved);
        }

        // A moved database may be the only available copy. Check it before
        // opening an engine can recreate its missing main file.
        string moved = Path.Combine(root, "moved");
        Directory.Move(main, moved);
        var target = new VerifiedDiskPlacement(moved, []);
        string resources = Path.Combine(moved, "_DBreezeResources");
        File.Move(resources, resources + ".held");
        Reject<FileNotFoundException>(() => target.ReplaceRegistration(original));
        File.Move(resources + ".held", resources);
        target.ReplaceRegistration(original);
        using (var db = target.OpenRegistered(moved, []))
            Check(db.Resources.Select<int>("edition") == 71 && Read(db, "orders") == 92);

        // A freshly provisioned schema has neither auxiliary table yet.
        string empty = Path.Combine(root, "empty");
        var fresh = new VerifiedDiskPlacement(empty, []);
        fresh.CreateRegistered();
        var changed = new VerifiedDiskPlacement(empty, [new("orders", empty)]);
        changed.ReplaceRegistration(fresh);
        Check(!File.Exists(Path.Combine(empty, "_DBreezeResources")));
        Check(!File.Exists(Path.Combine(empty, "_DBreezeTextIndexer")));
        using var first = changed.OpenRegistered(empty, [new("orders", empty)]);
        Put(first, "orders", 42);
        Check(Read(first, "orders") == 42);
    }

    private static void RegistrationModes(string root)
    {
        string other = Path.Combine(root, "other");
        using (var independent = new DBreezeEngine(other))
            Put(independent, "another", 92);

        foreach (bool memory in new[] { false, true })
        {
            string main = Path.Combine(root, memory ? "memory" : "disk");
            string disk = memory ? other : main;
            // Only the order changes. The other database has a complete file set
            // under the same first table number.
            var persistent = new Dictionary<string, string> { ["orders"] = disk, ["ord*"] = "" };
            var temporary = new Dictionary<string, string> { ["ord*"] = "", ["orders"] = disk };
            var rules = memory ? temporary : persistent;
            var original = new VerifiedDiskPlacement(main, rules);
            var proposed = new VerifiedDiskPlacement(main, memory ? persistent : temporary);
            using (var seed = original.Open(main, rules))
                Put(seed, "orders", 71);
            original.Register();

            var before = Files(root);
            Expect<InvalidDataException>(() => proposed.ReplaceRegistration(original));
            Unchanged(root, before);
            using var db = original.OpenRegistered(main, rules);
            using var tx = db.GetTransaction();
            var row = tx.Select<int, int>("orders", 1);
            Check(memory ? !row.Exists : row.Exists && row.Value == 71);
        }
    }

    // The existing AlternativeDiskTableReopens test has closed a valid database.
    // A second, equally valid deployment can use the same filename for its own data.
    internal static void CheckSeparateInstances(string root, string main, string alternative)
    {
        const string table = "alternative-table";
        string otherMain = Path.Combine(root, "other-main");
        string otherData = Path.Combine(root, "other-alternative");
        var rules = new Dictionary<string, string> { ["alternative*"] = alternative };
        var otherRules = new Dictionary<string, string> { ["alternative*"] = otherData };
        var first = new VerifiedDiskPlacement(main, rules);
        var second = new VerifiedDiskPlacement(otherMain, otherRules);
        first.Register();
        second.CreateRegistered();
        string otherFile;
        using (var db = second.OpenRegistered(otherMain, otherRules))
        {
            using var tx = db.GetTransaction();
            tx.Insert(table, 1, "other-instance");
            tx.Commit();
            otherFile = db.Scheme.GetTablePathFromTableName(table);
        }
        string file;
        using (var db = first.OpenRegistered(main, rules))
            file = db.Scheme.GetTablePathFromTableName(table);
        Check(File.Exists(file) && File.Exists(otherFile));
        Check(Path.GetFileName(file) == Path.GetFileName(otherFile));
        Check(Path.GetDirectoryName(file) == alternative && Path.GetDirectoryName(otherFile) == otherData);

        var snapshot = Files(root);
        Expect<InvalidOperationException>(() => first.OpenRegistered(main, otherRules).Dispose());
        Expect<InvalidOperationException>(() => first.OpenRegistered(otherMain, otherRules).Dispose());
        Expect<InvalidOperationException>(() => second.OpenRegistered(otherMain, rules).Dispose());
        Expect<InvalidOperationException>(() => second.OpenRegistered(main, rules).Dispose());
        Unchanged(root, snapshot);

        using var a = first.OpenRegistered(main, rules);
        using var b = second.OpenRegistered(otherMain, otherRules);
        using var readA = a.GetTransaction();
        using var readB = b.GetTransaction();
        Check(readA.Select<int, string>(table, 1).Value == "stored-on-disk");
        Check(readB.Select<int, string>(table, 1).Value == "other-instance");
    }
}
