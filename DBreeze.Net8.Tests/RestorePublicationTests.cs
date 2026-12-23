using DBreeze;
using System.Buffers.Binary;
using System.Reflection;

internal static class RestorePublicationTests
{
    internal static void Run(string root)
    {
        LargeActiveSource(root);
        var hook = typeof(DBreezeEngine).Assembly.GetType("DBreeze.Storage.DurabilityTestHooks")?
            .GetField("Handler", BindingFlags.Static | BindingFlags.NonPublic);
        if (hook == null) return;
        foreach (bool own in new[] { false, true })
        {
            Interrupt(root, hook, own, "restore.before-replace", false);
            Interrupt(root, hook, own, "restore.before-cleanup", true);
        }
        Interrupt(root, hook, false, "restore.copy.flushed", false);
    }

    // Cross the copy buffer and restore a range spanning two chunks.
    private static void LargeActiveSource(string root)
    {
        string home = Path.Combine(root, Guid.NewGuid().ToString("N"));
        string path = Path.Combine(home, "incoming");
        var expected = new byte[150000];
        new Random(13).NextBytes(expected);
        string prepared;
        using (var seed = new DBreezeEngine(home))
        {
            using var tx = seed.GetTransaction();
            tx.Insert("donor", 2, expected);
            tx.Commit();
            prepared = seed.Scheme.GetTablePathFromTableName("donor");
        }
        File.Copy(prepared, path);
        byte[] image = File.ReadAllBytes(path);
        int start = image.AsSpan().IndexOf(expected.AsSpan(0, 32));
        if (start < 0) throw new Exception("Missing fixture value");
        byte[] log = new byte[expected.Length + 10];
        log[0] = 1;
        BinaryPrimitives.WriteInt32BigEndian(log.AsSpan(2), start);
        BinaryPrimitives.WriteInt32BigEndian(log.AsSpan(6), expected.Length);
        expected.CopyTo(log, 10);
        byte[] marker = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(marker, long.MinValue + log.Length);
        Array.Clear(image, start, expected.Length);
        File.WriteAllBytes(path, image);
        File.WriteAllBytes(path + ".rol", log);
        File.WriteAllBytes(path + ".rhp", marker);
        using (var db = new DBreezeEngine(home))
        {
            using var tx = db.GetTransaction();
            tx.RestoreTableFromTheOtherFile("orders", path);
            if (!tx.Select<int, byte[]>("orders", 2).Value.SequenceEqual(expected))
                throw new Exception("Incomplete committed image");
        }
        using var reopen = new DBreezeEngine(home);
        using var read = reopen.GetTransaction();
        if (!read.Select<int, byte[]>("orders", 2).Value.SequenceEqual(expected) ||
            File.Exists(path) || File.Exists(path + ".rol") || File.Exists(path + ".rhp"))
            throw new Exception("Incomplete replacement after reopen");
    }

    private static void Interrupt(string root, FieldInfo hook, bool own, string checkpoint, bool published)
    {
        string home = Path.Combine(root, Guid.NewGuid().ToString("N"));
        string donor, dest;
        using (var seed = new DBreezeEngine(home))
        {
            using var tx = seed.GetTransaction();
            tx.SynchronizeTables("orders", "donor");
            tx.Insert("orders", 1, 10);
            tx.Insert("donor", 2, 22);
            tx.Commit();
            tx.Insert("orders", 1, 11);
            tx.Commit();
            donor = seed.Scheme.GetTablePathFromTableName("donor");
            dest = seed.Scheme.GetTablePathFromTableName("orders");
        }

        string source = own ? donor : Path.Combine(home, "incoming");
        if (!own)
        {
            // A complete before-image with a different value in the data file.
            byte[] data = File.ReadAllBytes(donor);
            int i = data.AsSpan().IndexOf(new byte[] { 128, 0, 0, 2, 128, 0, 0, 22 });
            if (i < 0) throw new Exception("Missing fixture row");
            byte[] undo = new byte[data.Length + 10];
            undo[0] = 1;
            BinaryPrimitives.WriteInt32BigEndian(undo.AsSpan(6), data.Length);
            data.CopyTo(undo, 10);
            data[i + 7] = 99;
            byte[] marker = new byte[8];
            BinaryPrimitives.WriteInt64BigEndian(marker, long.MinValue + undo.Length);
            File.WriteAllBytes(source + ".rol", undo);
            File.WriteAllBytes(source + ".rhp", marker);
            File.WriteAllBytes(source, data);
        }
        string[] paths = { source, source + ".rol", source + ".rhp", dest, dest + ".rol", dest + ".rhp" };
        var snapshot = paths.Select(File.ReadAllBytes).ToArray();
        using (var db = new DBreezeEngine(home))
        {
            using var tx = db.GetTransaction();
            tx.SynchronizeTables("orders", "donor", "log");
            tx.Insert("log", 3, 33);
            object previous = hook.GetValue(null);
            bool hit = false;
            hook.SetValue(null, (Action<string>)(point =>
            {
                if (point != checkpoint) return;
                hit = true;
                throw new IOException("interrupted");
            }));
            try
            {
                tx.RestoreTableFromTheOtherFile("orders", own ? "donor" : source, own);
                throw new Exception("Missing interruption at " + checkpoint);
            }
            catch (IOException e) when (hit)
            {
                if (published && !e.Message.Contains("replaced")) throw;
            }
            finally { hook.SetValue(null, previous); }

            if (tx.Count("orders") != 1 || tx.Select<int, int>("orders", published ? 2 : 1).Value != (published ? 22 : 11))
                throw new Exception("Incorrect destination at " + checkpoint);
            if (own && tx.Count("donor") != (published ? 0UL : 1UL))
                throw new Exception("Closed source still bound at " + checkpoint);
            tx.Commit();
        }
        if (!published)
            for (int i = 0; i < paths.Length; ++i)
                if (!File.ReadAllBytes(paths[i]).SequenceEqual(snapshot[i]))
                    throw new Exception("Files changed before replacement at " + checkpoint);
        if (Directory.GetFiles(home, "*.restore-*").Length != 0) throw new Exception("Temporary file left behind");
        using (var db = new DBreezeEngine(home))
        {
            using var tx = db.GetTransaction();
            tx.SynchronizeTables("orders", "donor", "log");
            if (tx.Select<int, int>("log", 3).Value != 33 ||
                tx.Select<int, int>("orders", published ? 2 : 1).Value != (published ? 22 : 11))
                throw new Exception("Wrong state on reopen at " + checkpoint);
            if (!published)
            {
                tx.RestoreTableFromTheOtherFile("orders", own ? "donor" : source, own);
                if (tx.Select<int, int>("orders", 2).Value != 22)
                    throw new Exception("Retry failed at " + checkpoint);
            }
        }
    }
}
