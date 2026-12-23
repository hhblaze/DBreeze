using DBreeze;
using DBreeze.Storage;
using System.Buffers.Binary;
using System.Reflection;

internal static class RestoreArchiveTests
{
    internal static void Run(string root)
    {
        foreach (bool own in new[] { false, true })
        foreach (int length in new[] { 17, 155000 })
            Replace(Path.Combine(root, Guid.NewGuid().ToString("N")), own, length);

        var hook = typeof(DBreezeEngine).Assembly.GetType("DBreeze.Storage.DurabilityTestHooks")?
            .GetField("Handler", BindingFlags.Static | BindingFlags.NonPublic);
        if (hook == null) return;
        foreach (string step in new[] { "restore.archive.begin", "restore.archive.chunk",
                     "restore.archive.prepared", "restore.before-replace",
                     "restore.archive.before-finalize", "restore.before-cleanup" })
            Interrupt(Path.Combine(root, Guid.NewGuid().ToString("N")), step, hook);
    }

    private static void Put(DBreezeEngine db, string name, int key, byte[] value)
    {
        using var tx = db.GetTransaction();
        tx.Insert(name, key, value);
        tx.Commit();
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    private static DBreezeConfiguration Config(string path)
    {
        var config = new DBreezeConfiguration { DBreezeDataFolderName = Path.Combine(path, "main") };
        config.Backup.BackupFolderName = Path.Combine(path, "archive");
        return config;
    }

    private static string Recover(string path)
    {
        string target = Path.Combine(path, "copy");
        new BackupRestorer { DataBaseFolder = target, BackupFolder = Path.Combine(path, "archive") }.StartRestoration();
        return target;
    }

    private static void Replace(string path, bool own, int length)
    {
        var cfg = Config(path);
        cfg.AlternativeTablesLocations.Add("orders", Path.Combine(path, "alternative"));
        byte[] expected = new byte[length];
        new Random(11).NextBytes(expected);
        string dest;
        using (var db = new DBreezeEngine(cfg))
        {
            // An external table numbered 10000001 must not clear our first table.
            Put(db, "keep", 4, new byte[] { 39 });
            Put(db, "orders", 1, new byte[length < 100 ? 170000 : 9]);
            string source = "donor";
            if (own)
                Put(db, source, 2, expected);
            else
            {
                using (var other = new DBreezeEngine(Path.Combine(path, "outside")))
                {
                    Put(other, "input", 2, expected);
                    source = other.Scheme.GetTablePathFromTableName("input");
                }
                // Restore must archive the committed image after applying rollback.
                byte[] data = File.ReadAllBytes(source);
                int start = data.AsSpan().IndexOf(expected);
                Check(start >= 0, "Missing input data");
                var log = new byte[10 + length];
                log[0] = 1;
                BinaryPrimitives.WriteInt32BigEndian(log.AsSpan(2), start);
                BinaryPrimitives.WriteInt32BigEndian(log.AsSpan(6), length);
                expected.CopyTo(log, 10);
                var marker = new byte[8];
                BinaryPrimitives.WriteInt64BigEndian(marker, long.MinValue + log.Length);
                Array.Clear(data, start, length);
                File.WriteAllBytes(source, data);
                File.WriteAllBytes(source + ".rol", log);
                File.WriteAllBytes(source + ".rhp", marker);
            }
            using var tx = db.GetTransaction();
            tx.SynchronizeTables("orders", "donor", "log");
            tx.Insert("log", 1, 21);
            tx.Commit();
            tx.RestoreTableFromTheOtherFile("orders", source, own);
            tx.Rollback();
            tx.Insert("log", 2, 22);
            tx.Commit();
            dest = db.Scheme.GetTablePathFromTableName("orders");
        }

        string copy = Recover(path);
        string recovered = Path.Combine(copy, Path.GetFileName(dest));
        Check(File.ReadAllBytes(dest).AsSpan().SequenceEqual(File.ReadAllBytes(recovered)), "Wrong restored image");
        Check(new FileInfo(recovered + ".rol").Length == 0, "Stale rollback tail");
        Check(BinaryPrimitives.ReadInt64BigEndian(File.ReadAllBytes(recovered + ".rhp")) == long.MinValue,
            "Restored rollback marker is active");
        using var restored = new DBreezeEngine(copy);
        using var read = restored.GetTransaction();
        Check(read.Count("orders") == 1 && read.Select<int, byte[]>("orders", 2).Value.AsSpan().SequenceEqual(expected),
            "Wrong archived value");
        Check(read.Select<int, byte[]>("keep", 4).Value[0] == 39, "Lost unrelated table");
        Check(read.Select<int, int>("log", 1).Value == 21 && read.Select<int, int>("log", 2).Value == 22,
            "Archive append position lost");
        if (own) Check(read.Count("donor") == 0, "Restored a consumed donor");
    }

    private static void Interrupt(string path, string step, FieldInfo hook)
    {
        bool uncertain = step == "restore.archive.before-finalize";
        bool published = uncertain || step == "restore.before-cleanup";
        using (var db = new DBreezeEngine(Config(path)))
        {
            Put(db, "donor", 2, new byte[150000]);
            Put(db, "orders", 1, new byte[] { 41 });
            using var tx = db.GetTransaction();
            tx.SynchronizeTables("orders", "donor");
            object previous = hook.GetValue(null);
            bool hit = false;
            try
            {
                hook.SetValue(null, (Action<string>)(point =>
                {
                    if (point == step && !hit) { hit = true; throw new IOException(step); }
                }));
                tx.RestoreTableFromTheOtherFile("orders", "donor", true);
                throw new Exception("Missed interruption " + step);
            }
            catch (IOException e) when (hit)
            {
                Check(!published || e.Message.Contains("replaced"), "Ambiguous restore result");
            }
            finally { hook.SetValue(null, previous); }
            Check(tx.Select<int, byte[]>("orders", published ? 2 : 1).Exists, "Wrong working tree " + step);
            Check(tx.Count("donor") == (published ? 0UL : 1UL), "Wrong donor state " + step);
            if (!published)
            {
                tx.Insert("orders", 3, new byte[] { 42 });
                tx.Commit();
            }
        }
        if (uncertain)
        {
            try { Recover(path); }
            catch (InvalidDataException) { return; }
            throw new Exception("Accepted unfinalized replacement");
        }

        using var copy = new DBreezeEngine(Recover(path));
        using var read = copy.GetTransaction();
        Check(read.Select<int, byte[]>("orders", published ? 2 : 1).Exists, "Wrong backup version " + step);
        Check(read.Count("donor") == (published ? 0UL : 1UL), "Wrong backup source " + step);
        if (!published) Check(read.Select<int, byte[]>("orders", 3).Exists, "Broken archive tail " + step);
    }
}
