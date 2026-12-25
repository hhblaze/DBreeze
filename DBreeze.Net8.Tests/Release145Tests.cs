using System.Buffers.Binary;
using DBreeze;
using DBreeze.DataTypes;
using DBreeze.Deployment;

internal static class Release145Tests
{
    internal static void Run(string root)
    {
        var failures = new List<Exception>();
        void Test(string name, Action action)
        {
            try { action(); Console.WriteLine($"PASS {name}"); }
            catch (Exception ex) { failures.Add(new Exception(name, ex)); }
        }
        Test("V1-001", () => ClosedSchema(root));
        foreach (bool disk in new[] { false, true })
        foreach (bool rollback in new[] { false, true })
        foreach (bool highFirst in new[] { false, true })
        foreach (string op in new[] { "replace", "between", "empty", "twice", "closed" })
            Test($"{(op is "replace" or "between" or "empty" ? "V1-002" : "V1-003")} {op} disk={disk} rollback={rollback} highFirst={highFirst}",
                () => Replace(root, disk, rollback, highFirst, op));
        foreach (int length in new[] { -1, 0, 64, 92 })
            Test($"V1-004 length={length}", () => Restore(root, length));
        if (failures.Count != 0) throw new AggregateException(failures);
    }

    private static string Folder(string root) =>
        Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;

    private static void Check(bool success, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!success) throw new Exception($"Release regression at line {line}");
    }

    private static void ClosedSchema(string root)
    {
        string path = Folder(root);
        string from = Path.Combine(path, "from"), to = Path.Combine(path, "to");
        static Dictionary<string, string> Rules(string dir) =>
            new() { ["cold"] = Path.Combine(dir, "alt"), ["cache"] = "" };
        var original = new VerifiedDiskPlacement(Path.Combine(from, "db"), Rules(from));
        Directory.CreateDirectory(Path.Combine(from, "alt"));
        using (var db = original.Open(Path.Combine(from, "db"), Rules(from)))
        using (var tx = db.GetTransaction())
        {
            tx.SynchronizeTables("orders", "cold", "cache", "заказ𐐀");
            tx.Insert("orders", 1, 71);
            tx.Insert("cold", 1, 91);
            tx.Insert("cache", 1, 66);
            tx.Insert("заказ𐐀", 1, new byte[150000]);
            tx.Commit();
        }
        var snapshot = original.CaptureClosedFileSet();
        Directory.Move(from, to);
        var target = new VerifiedDiskPlacement(Path.Combine(to, "db"), Rules(to));
        var schema = Path.Combine(to, "db", "_DBreezeSchema");
        var data = File.ReadAllBytes(schema);
        data[^1] ^= 1;
        File.WriteAllBytes(schema, data);
        var before = Directory.GetFiles(to, "*", SearchOption.AllDirectories).ToDictionary(f => f, File.ReadAllBytes);
        try { target.RegisterMovedFileSet(original, snapshot); throw new Exception("Invalid schema accepted"); }
        catch (Exception ex) when (ex.GetBaseException() is InvalidDataException) { }
        Check(Directory.GetFiles(to, "*", SearchOption.AllDirectories).Length == before.Count);
        foreach (var (file, bytes) in before) Check(bytes.SequenceEqual(File.ReadAllBytes(file)));
        data[^1] ^= 1;
        File.WriteAllBytes(schema, data);
        target.RegisterMovedFileSet(original, snapshot);
        using var opened = target.OpenRegistered(Path.Combine(to, "db"), Rules(to));
        using var reader = opened.GetTransaction();
        Check(reader.Select<int, int>("cold", 1).Value == 91);
    }

    private static void Replace(string root, bool disk, bool rollback, bool highFirst, string op)
    {
        using var db = new DBreezeEngine(new DBreezeConfiguration
        {
            DBreezeDataFolderName = Folder(root),
            Storage = disk ? DBreezeConfiguration.eStorage.DISK : DBreezeConfiguration.eStorage.MEMORY
        });
        using (var seed = db.GetTransaction())
        {
            using var a = seed.InsertTable("t", 4, 0);
            using var b = seed.InsertTable("t", 4, 1);
            a.Insert(1, 111);
            b.Insert(1, 112);
            seed.Commit();
        }
        using var tx = db.GetTransaction();
        if (op is "replace" or "between" or "empty") tx.Insert("t", 4, Array.Empty<byte>());
        else tx.RemoveKey("t", 4);
        using var temp = op == "twice" ? tx.InsertTable("t", 4, 0) : null;
        if (temp != null) temp.Insert(9, 99);
        if (op == "closed")
        {
            using var closed = tx.InsertTable("t", 4, 0);
            closed.Insert(9, 99);
        }
        if (op is "closed" or "twice") tx.RemoveKey("t", 4);
        using var next = op is "between" or "empty" ? null : tx.InsertTable("t", 4, 0);
        next?.Insert(2, 222);

        using var opened = new ManualResetEventSlim();
        using var finished = new ManualResetEventSlim();
        var reader = Task.Factory.StartNew(() =>
        {
            using var r = db.GetTransaction();
            using var first = r.SelectTable("t", 4, highFirst ? 1u : 0u);
            using var second = r.SelectTable("t", 4, highFirst ? 0u : 1u);
            using var row = r.Select<int, byte[]>("t", 4).GetTable(0);
            var low = highFirst ? second : first;
            var high = highFirst ? first : second;
            try
            {
                Check(low.Count() == 1 && low.Select<int, int>(1).Value == 111);
                Check(high.Select<int, int>(1).Value == 112 && row.Select<int, int>(1).Value == 111);
            }
            finally { opened.Set(); }
            if (!finished.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException();
            if (rollback)
            {
                int a = low.Select<int, int>(1).Value, b = high.Select<int, int>(1).Value;
                if (a != 111 || b != 112) throw new Exception($"after rollback {a} {b}, old {low.Count()}, new {low.Select<int, int>(-1).Value}");
                Check(low.Select<int, int>(-1).Value == 99 && row.Select<int, int>(-1).Value == 99);
            }
            else foreach (var old in new[] { low, high, row })
            {
                try { old.Count(); throw new Exception("Old handle survived replacement"); }
                catch (InvalidOperationException ex) when (ex is not ObjectDisposedException) { }
            }
            using var fresh = r.SelectTable("t", 4, 0);
            if (op == "empty" && !rollback) Check(fresh.Count() == 0);
            else Check(fresh.Select<int, int>(rollback ? -1 : 2).Value == (rollback ? 99 : 222));
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            if (WaitHandle.WaitAny([opened.WaitHandle, ((IAsyncResult)reader).AsyncWaitHandle], 15000) == WaitHandle.WaitTimeout)
                throw new TimeoutException();
            using var later = op == "between" ? tx.InsertTable("t", 4, 0) : null;
            later?.Insert(2, 222);
            if (rollback)
            {
                tx.Rollback();
                using var again = tx.InsertTable("t", 4, 0);
                again.Insert(-1, 99);
            }
            tx.Commit();
        }
        finally { finished.Set(); reader.GetAwaiter().GetResult(); }
    }

    private static void Restore(string root, int length)
    {
        string folder = Folder(root);
        string file;
        using (var db = new DBreezeEngine(folder))
        using (var tx = db.GetTransaction())
        {
            tx.Insert("items", 7, 71);
            tx.Commit();
            file = db.Scheme.GetTablePathFromTableName("items");
        }
        byte[] image = File.ReadAllBytes(file);
        Check(image.Length > length);
        byte[] log = new byte[10 + image.Length];
        log[0] = 1;
        BinaryPrimitives.WriteInt32BigEndian(log.AsSpan(6), image.Length);
        image.CopyTo(log, 10);
        byte[] marker = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(marker, (1UL << 63) | (uint)log.Length);
        if (length < 0) File.Delete(file);
        else File.WriteAllBytes(file, image[..length]);
        File.WriteAllBytes(file + ".rol", log);
        File.WriteAllBytes(file + ".rhp", marker);
        using (var db = new DBreezeEngine(folder))
        using (var tx = db.GetTransaction())
        {
            Check(tx.Count("items") == 1);
            Check(tx.Select<int, int>("items", 7).Value == 71);
            tx.Insert("items", 8, 82);
            tx.Commit();
        }
        using var again = new DBreezeEngine(folder);
        using var read = again.GetTransaction();
        Check(read.Select<int, int>("items", 7).Value == 71 && read.Select<int, int>("items", 8).Value == 82);
    }
}
