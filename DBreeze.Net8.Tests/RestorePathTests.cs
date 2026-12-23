using DBreeze;
using System.Runtime.InteropServices;

internal static class RestorePathTests
{
    internal static void Run(string root)
    {
        foreach (bool alternative in new[] { false, true })
        foreach (string suffix in new[] { "", ".rol", ".rhp" })
        {
            Check(root, alternative, suffix, fresh: true);
            Check(root, alternative, suffix, fresh: false);
            Check(root, alternative, suffix, fresh: false, warm: true);
        }
        AllocationChanged(root);
        foreach (bool alternative in new[] { false, true })
        foreach (bool exists in new[] { false, true })
            LocalDonorPath(root, alternative, exists);
        if (!OperatingSystem.IsWindows()) return;
        foreach (bool alternative in new[] { false, true })
            AlternateDirectoryName(root, alternative ? "donor" : null);
        foreach (var mask in new[] { "don*", "do$", "*", "d#/one", "😀*" })
            AlternateDirectoryName(root, mask);
        foreach (bool owned in new[] { false, true })
            LinkedSource(root, owned);
        foreach (string suffix in new[] { "", ".rol", ".rhp" })
        foreach (bool fresh in new[] { false, true })
            if (!Check(root, false, suffix, fresh, link: true))
            {
                Console.WriteLine("SKIP RestorePathTests hard links (filesystem or permission)");
                return;
            }
    }

    private static void LocalDonorPath(string root, bool alternative, bool exists)
    {
        string home = Path.Combine(root, Guid.NewGuid().ToString("N"));
        string alt = Path.Combine(home, "alt");
        DBreezeConfiguration Options() => new()
        {
            DBreezeDataFolderName = home,
            AlternativeTablesLocations = alternative ? new() { ["donor"] = alt } : new()
        };
        string file;
        using (var seed = new DBreezeEngine(Options()))
        {
            using var tx = seed.GetTransaction();
            tx.SynchronizeTables("orders", "donor");
            tx.Insert("donor", 1, 71);
            if (exists) tx.Insert("orders", 1, 11);
            tx.Commit();
            file = seed.Scheme.GetTablePathFromTableName("donor");
        }
        byte[] before = File.ReadAllBytes(file);
        using var db = new DBreezeEngine(Options());
        using (var tx = db.GetTransaction())
        {
            tx.SynchronizeTables("orders", "donor", "log");
            tx.Insert("log", 1, 42);
            string relative = Path.GetRelativePath(Environment.CurrentDirectory, file);
            if (OperatingSystem.IsWindows()) relative = relative.ToUpperInvariant();
            try
            {
                tx.RestoreTableFromTheOtherFile("orders", relative);
                throw new Exception("An internal donor was consumed as an external file.");
            }
            catch (ArgumentException ex) when (ex.ParamName == "newTableFullPath" && ex.Message.Contains("donor")) { }
            if (db.Scheme.IfUserTableExists("orders") != exists || !before.SequenceEqual(File.ReadAllBytes(file)) ||
                (exists && tx.Select<int, int>("orders", 1).Value != 11))
                throw new Exception("A rejected path changed a participant.");
            tx.RestoreTableFromTheOtherFile("orders", "donor", true);
            tx.Commit();
        }
        using var check = db.GetTransaction();
        if (check.Select<int, int>("orders", 1).Value != 71 || check.Select<int, int>("log", 1).Value != 42 ||
            check.Select<int, int>("donor", 1).Exists || File.Exists(file))
            throw new Exception("Named retry did not consume the donor correctly.");
    }

    private static void AlternateDirectoryName(string root, string mask)
    {
        string home = Path.Combine(root, Guid.NewGuid().ToString("N"));
        if (!Path.IsPathFullyQualified(home) || home[1] != ':') return;
        string name = mask switch { "d#/one" => "donor/one", "😀*" => "😀donor", _ => "donor" };
        DBreezeConfiguration Options() => new()
        {
            DBreezeDataFolderName = home,
            AlternativeTablesLocations = mask == null ? new() : new()
            {
                [mask] = Path.Combine(home, "alt"),
                [mask == "😀*" ? "😁*" : "down*"] = Path.Combine(home, "unused"),
                ["transient*"] = String.Empty
            }
        };
        string file;
        using (var seed = new DBreezeEngine(Options()))
        {
            using var write = seed.GetTransaction();
            write.Insert(name, 1, 71);
            write.Commit();
            file = seed.Scheme.GetTablePathFromTableName(name);
        }
        using var db = new DBreezeEngine(Options());
        using var tx = db.GetTransaction();
        try
        {
            tx.RestoreTableFromTheOtherFile("orders", @"\\?\" + file);
            throw new Exception("An alternate spelling consumed a registered donor.");
        }
        catch (ArgumentException ex) when (ex.ParamName == "newTableFullPath" && ex.Message.Contains(name)) { }
        if (db.Scheme.IfUserTableExists("orders") || tx.Select<int, int>(name, 1).Value != 71)
            throw new Exception("An alternate directory name changed the transfer.");
    }

    private static void LinkedSource(string root, bool owned)
    {
        string home = Path.Combine(root, Guid.NewGuid().ToString("N"));
        string retained = Path.Combine(home, "retained");
        string file;
        using (var seed = new DBreezeEngine(home))
        {
            using var write = seed.GetTransaction();
            write.SynchronizeTables("orders", "donor");
            write.Insert("orders", 1, 11);
            write.Insert("donor", 1, 71);
            write.Commit();
            file = seed.Scheme.GetTablePathFromTableName("donor");
        }
        byte[] before = File.ReadAllBytes(file);
        if (!CreateHardLinkW(retained, file, IntPtr.Zero))
        {
            int error = Marshal.GetLastWin32Error();
            if (error is 1 or 5 or 50 or 1314) return;
            throw new IOException("Cannot create linked donor, error " + error);
        }

        using (var db = new DBreezeEngine(home))
        {
            using var tx = db.GetTransaction();
            tx.SynchronizeTables("orders", "donor");
            tx.RestoreTableFromTheOtherFile("orders", owned ? "donor" : retained, owned);
            if (tx.Select<int, int>("orders", 1).Value != 71) throw new Exception("Lost linked source.");
            tx.Insert("orders", 1, 92);
            tx.Commit();
        }
        if (File.Exists(owned ? file : retained) || !before.SequenceEqual(File.ReadAllBytes(owned ? retained : file)))
            throw new Exception("A later write also changed the retained file.");
        using var check = new DBreezeEngine(home);
        using var read = check.GetTransaction();
        if (read.Select<int, int>("orders", 1).Value != 92 || (!owned && read.Select<int, int>("donor", 1).Value != 71))
            throw new Exception("Linked records did not become independent.");
    }

    private static void AllocationChanged(string root)
    {
        var hooks = typeof(DBreezeEngine).Assembly.GetType("DBreeze.Storage.DurabilityTestHooks", true);
        var handler = hooks.GetField("Handler", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        if (handler == null) return; // Release without test hooks
        object previous = handler.GetValue(null);
        string home = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
        string file;
        using (var db = new DBreezeEngine(home))
        {
            using var seed = db.GetTransaction();
            seed.Insert("log", 3, 33);
            seed.Commit();
            file = db.Scheme.GetTablePathFromTableName("log");
        }
        string source = Path.Combine(home, (ulong.Parse(Path.GetFileName(file)) + 2).ToString() + ".rol");
        File.Copy(file, source);
        byte[] before = File.ReadAllBytes(source);
        using (var db = new DBreezeEngine(home))
        {
            using var tx = db.GetTransaction();
            tx.SynchronizeTables("orders", "log", "advance");
            tx.Insert("log", 4, 44);
            bool advanced = false;
            try
            {
                handler.SetValue(null, (Action<string>)(point =>
                {
                    if (point != "scheme.open.before-recheck" || advanced) return;
                    advanced = true;
                    tx.Insert("advance", 5, 55);
                }));
                tx.RestoreTableFromTheOtherFile("orders", source);
                throw new Exception("Accepted a conflict with the actual allocated number");
            }
            catch (ArgumentException ex) when (advanced && ex.ParamName == "newTableFullPath") { }
            finally { handler.SetValue(null, previous); }
            tx.Commit();
        }
        using var check = new DBreezeEngine(home);
        using var read = check.GetTransaction();
        if (check.Scheme.IfUserTableExists("orders") || !File.ReadAllBytes(source).SequenceEqual(before) ||
            read.Select<int, int>("advance", 5).Value != 55 || read.Select<int, int>("log", 4).Value != 44)
            throw new Exception("Failed to isolate a late restore conflict");
    }

    private static bool Check(string root, bool alternative, string suffix, bool fresh, bool warm = false, bool link = false)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
        string home = Path.Combine(folder, "db");
        string target = alternative ? Path.Combine(folder, "other") : home;
        DBreezeEngine Open()
        {
            var cfg = new DBreezeConfiguration { DBreezeDataFolderName = home };
            if (alternative) cfg.AlternativeTablesLocations.Add("orders", target);
            return new DBreezeEngine(cfg);
        }

        string previous, path;
        using (var db = Open())
        {
            using var seed = db.GetTransaction();
            seed.SynchronizeTables("log", "orders");
            seed.Insert("log", 3, 33);
            if (!fresh) seed.Insert("orders", 1, 11);
            seed.Commit();
            previous = db.Scheme.GetTablePathFromTableName("log");
            path = fresh ? Path.Combine(target, (ulong.Parse(Path.GetFileName(previous)) + 1).ToString())
                         : db.Scheme.GetTablePathFromTableName("orders");
        }

        Directory.CreateDirectory(target);
        string file = path + suffix;
        if (fresh) File.Copy(previous, file);
        if (link)
        {
            string alias = Path.Combine(folder, "source");
            if (suffix.Length != 0) File.Copy(previous, alias);
            if (!CreateHardLinkW(alias + suffix, file, IntPtr.Zero))
            {
                int error = Marshal.GetLastWin32Error();
                if (error is 1 or 5 or 50 or 1314) return false;
                throw new IOException("Cannot create test link, error " + error);
            }
            file = alias;
        }

        string[] paths = { path, path + ".rol", path + ".rhp", file, file + ".rol", file + ".rhp" };
        string[] Snapshot() => paths.Select(f => File.Exists(f) ? Convert.ToBase64String(File.ReadAllBytes(f)) : "-").ToArray();
        var before = Snapshot();
        using (var db = Open())
        {
            using var tx = db.GetTransaction();
            tx.SynchronizeTables("log", "orders");
            if (warm && tx.Select<int, int>("orders", 1).Value != 11) throw new Exception("Seed lost");
            tx.Insert("log", 4, 44);
            string input = Path.GetRelativePath(Environment.CurrentDirectory, file);
            if (warm && OperatingSystem.IsWindows()) input = input.ToUpperInvariant();
            try
            {
                tx.RestoreTableFromTheOtherFile("orders", input);
                throw new InvalidOperationException("Accepted overlapping files: " + input);
            }
            catch (ArgumentException ex) when (ex.ParamName == "newTableFullPath") { }
            tx.Commit();
        }
        if (!before.SequenceEqual(Snapshot())) throw new Exception("Restore modified overlapping files");
        using var reopened = Open();
        using var read = reopened.GetTransaction();
        if (reopened.Scheme.IfUserTableExists("orders") == fresh || read.Select<int, int>("log", 4).Value != 44 ||
            (!fresh && read.Select<int, int>("orders", 1).Value != 11))
            throw new Exception("A rejected restore changed the schema, data or independent commit");
        if (fresh)
        {
            // Remove only the fixture from the prospective slot. The rejected call must not consume its number.
            File.Delete(path + suffix);
            read.Insert("orders", 2, 22);
            read.Commit();
            if (reopened.Scheme.GetTablePathFromTableName("orders") != path)
                throw new Exception("Rejected restore reserved a table number");
        }
        return true;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateHardLinkW(string file, string existing, IntPtr reserved);
}
