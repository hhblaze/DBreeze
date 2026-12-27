using System.Reflection;
using DBreeze;
using DBreeze.Storage;
internal static class ReadViewBudgetTests
{
    private const BindingFlags Internal = BindingFlags.Instance | BindingFlags.NonPublic;
    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    // Opt-in: use a local filesystem with sparse file support. The test
    // exercises real offsets without writing a dense 300 GiB fixture.
    internal static void LargeViews(string root)
    {
        if (!Environment.Is64BitProcess || !(OperatingSystem.IsWindows() || OperatingSystem.IsLinux()))
            throw new PlatformNotSupportedException("This sparse fixture requires 64-bit Windows or Linux.");

        const long GiB = 1L << 30;
        string directory = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
        LargeTableWarmup(Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName);
        string path = Path.Combine(directory, "1");
        using var configuration = new DBreezeConfiguration();
        var primary = new StorageLayer(path, new TrieSettings(), configuration);
        primary.Table_Dispose();
        try
        {
            MakeSparse(path);
            var offsets = new[] { GiB - 64, 64 * GiB - 64, 100 * GiB - 64, 256 * GiB - 64, 300 * GiB - 128 };
            byte[][] values = offsets.Select((_, i) => Enumerable.Repeat((byte)(i + 1), 128).ToArray()).ToArray();
            using (var stream = File.OpenWrite(path))
            {
                stream.SetLength(300 * GiB);
                for (int i = 0; i < offsets.Length; i++)
                {
                    stream.Position = offsets[i];
                    stream.Write(values[i]);
                }
            }

            var storage = new StorageLayer(path, new TrieSettings(), configuration);
            try
            {
                var read = typeof(StorageLayer).GetMethod("TableReadCommittedPoint", Internal)
                    .CreateDelegate<Func<long, int, byte[]>>(storage);
                object disk = typeof(StorageLayer).GetField("_tableStorage", Internal).GetValue(storage);
                var length = disk.GetType().GetField("_committedMappedLength", Internal);
                Check(read(64, 1)[0] == 0 && (long)length.GetValue(disk) == 256 * GiB,
                    "An oversized file must still receive the available prefix.");
                var views = (Array)disk.GetType().GetField("_additionalViews", Internal).GetValue(disk);
                Check(views.Cast<object>().All(view => view == null), "Unvisited views were allocated eagerly.");
                Parallel.For(0, 100, i =>
                {
                    int slot = i % offsets.Length;
                    Check(read(offsets[slot], 128).AsSpan().SequenceEqual(values[slot]), "Incorrect cross-view read.");
                });
                Check(views.Cast<object>().Count(view => view != null) == 5, "Unexpected number of views.");

                storage.Table_WriteByOffset(offsets[1], values[0]);
                storage.Rollback();
                Check(read(offsets[1], 128).AsSpan().SequenceEqual(values[1]), "Rollback crossed views incorrectly.");
                storage.Table_WriteByOffset(offsets[1], values[0]);
                storage.Commit();
                Check(read(offsets[1], 128).AsSpan().SequenceEqual(values[0]), "Stale view after commit.");
            }
            finally { storage.Table_Dispose(); }
        }
        finally
        {
            foreach (string suffix in new[] { "", ".rol", ".rhp" })
                File.Delete(path + suffix);
            Directory.Delete(directory);
        }
    }

    private static void MakeSparse(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            var info = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "fsutil.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true,
                ArgumentList = { "sparse", "setflag", path }
            };
            using var process = System.Diagnostics.Process.Start(info);
            process.WaitForExit();
            Check(process.ExitCode == 0 && (File.GetAttributes(path) & FileAttributes.SparseFile) != 0,
                "The test volume did not accept a sparse file.");
        }
    }

    // A cold read followed by a write must not create and discard a large
    // file mapping on every short transaction.
    private static void LargeTableWarmup(string directory)
    {
        string path;
        using (var seed = new DBreezeEngine(directory))
        using (var tx = seed.GetTransaction())
        {
            tx.Insert("orders", 1, 17);
            tx.Commit();
            path = seed.Scheme.GetTablePathFromTableName("orders");
        }
        try
        {
            MakeSparse(path);
            long size = (64L << 30) + 1;
            using (var stream = File.OpenWrite(path)) stream.SetLength(size);
            using var db = new DBreezeEngine(directory);
            using var reader = db.GetTransaction();
            var row = reader.Select<int, int>("orders", 1);
            object disk = DiskFor(row);
            FieldInfo length = disk.GetType().GetField("_committedMappedLength", Internal);
            Check(row.Value == 17 && (long)length.GetValue(disk) == 0, "One read created a large view.");
            for (int i = 0; i < 512; i++)
                Check(reader.Select<int, int>("orders", 1).Value == 17, "Large table lookup failed.");
            Check((long)length.GetValue(disk) == size, "Sustained reads did not enable a large view.");
            reader.Insert("orders", 1, 18);
            reader.Commit();
            Check(reader.Select<int, int>("orders", 1).Value == 18 && (long)length.GetValue(disk) == 0,
                "A short read after commit recreated the mapping.");
        }
        finally
        {
            // The folder was created for this invocation and contains a sparse fixture.
            foreach (string suffix in new[] { "", ".rol", ".rhp" })
                File.Delete(path + suffix);
        }
    }

    internal static void Run()
    {
        var registry = typeof(StorageLayer).Assembly.GetType("DBreeze.Storage.CommittedMappedReadBudgetRegistry", true);
        var budget = registry.GetNestedType("ViewBudget", BindingFlags.NonPublic);
        int page = Environment.SystemPageSize;
        object pool = Activator.CreateInstance(budget, Internal, null, new object[] { 5L * page + 1 }, null);
        var reserve = budget.GetMethod("Reserve", Internal).CreateDelegate<Func<long, long>>(pool);
        var release = budget.GetMethod("Release", Internal).CreateDelegate<Action<long>>(pool);
        Check(reserve(0) == 0 && reserve(-1) == 0, "Invalid request consumed budget.");
        Check(reserve(long.MaxValue) == 5L * page, "The grant must be clamped before rounding.");
        release(5L * page);
        Check(reserve(1) == 1, "Failed to grant a single byte.");
        Check(reserve(5L * page) == 4L * page, "The grant crossed the budget.");
        Check(reserve(1) == 0, "An exhausted budget accepted a new page.");
        release(1);
        release(4L * page);

        long[] grants = new long[64];
        Parallel.For(0, grants.Length, i => grants[i] = reserve(page));
        Check(grants.Sum() == 5L * page, "Concurrent readers exceeded or lost pages.");
        Parallel.ForEach(grants, g => { if (g != 0) release(g); });
        Check(reserve(6L * page) == 5L * page, "Pages were not returned.");
        release(5L * page);
    }

    internal static void SequentialWindows(string root)
    {
        string path = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
        using var engine = new DBreezeEngine(path);
        var values = Enumerable.Range(0, 2048).Select(k =>
            Enumerable.Range(0, 177 + k % 139).Select(i => (byte)(k + i * 7)).ToArray()).ToArray();
        using (var seed = engine.GetTransaction())
        {
            for (int i = 0; i < values.Length; i++) seed.Insert("stream", i, values[i]);
            seed.Commit();
        }
        using var tx = engine.GetTransaction();
        foreach (bool lazy in new[] { false, true })
        foreach (bool reverse in new[] { false, true })
        {
            tx.ValuesLazyLoadingIsOn = lazy;
            int pos = 0;
            foreach (var row in reverse ? tx.SelectBackward<int, byte[]>("stream") : tx.SelectForward<int, byte[]>("stream"))
            {
                int k = reverse ? values.Length - 1 - pos : pos;
                Check(k == row.Key && row.Value.AsSpan().SequenceEqual(values[k]), "Sequential window crossed a record.");
                pos++;
            }
            Check(pos == values.Length, "Short sequential window.");
        }
        var disk = DiskFor(tx.SelectForward<int, byte[]>("stream").First());
        var buffer = (byte[])disk.GetType().GetField("_sharedReadBuffer", Internal).GetValue(disk);
        if (Environment.Is64BitProcess)
            Check(buffer.Length == 32 * 1024, "Long scans did not reuse the large window.");
    }

    private static object DiskFor(object held)
    {
        object trieRow = held.GetType().GetField("_row", Internal).GetValue(held);
        object readRoot = trieRow.GetType().GetProperty("Root").GetValue(trieRow);
        object tree = readRoot.GetType().GetField("Tree").GetValue(readRoot);
        object layer = tree.GetType().GetField("Storage", Internal).GetValue(tree);
        return typeof(StorageLayer).GetField("_tableStorage", Internal).GetValue(layer);
    }

    internal static void PointReaders(string root)
    {
        SequentialWindows(root);
        if (!Environment.Is64BitProcess) return;
        string folder = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
        using var engine = new DBreezeEngine(folder);
        using (var seed = engine.GetTransaction())
        {
            for (int i = 0; i < 128; i++) seed.Insert("t", i, new byte[256]);
            seed.Commit();
        }
        using var tx = engine.GetTransaction();
        var held = tx.Select<int, byte[]>("t", 3);
        var disk = DiskFor(held);
        FieldInfo published = disk.GetType().GetField("_publishedPointGates", Internal);
        var gates = (object[])published.GetValue(disk);
        if (gates == null)
        {
            Check((long)disk.GetType().GetField("_committedMappedLength", Internal).GetValue(disk) == 0,
                "A mapped table did not publish its reader gates.");
            return;
        }
        byte[] replacement = Enumerable.Repeat((byte)79, 156).ToArray();
        Task writer;
        lock (gates[0])
        {
            writer = Task.Factory.StartNew(() =>
            {
                using var change = engine.GetTransaction();
                change.Insert("t", 3, replacement);
                change.Commit();
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Check(SpinWait.SpinUntil(() => published.GetValue(disk) == null, TimeSpan.FromSeconds(15)),
                "Writer did not withdraw point read access.");
            Check(!writer.IsCompleted, "Writer passed an active reader.");
        }
        Check(writer.Wait(TimeSpan.FromSeconds(15)), "Writer did not resume.");
        Check(held.Value.AsSpan().SequenceEqual(replacement), "Stale value after a write.");
        var workers = Enumerable.Range(0, 4).Select(id => Task.Factory.StartNew(() =>
        {
            using var reader = engine.GetTransaction();
            reader.ValuesLazyLoadingIsOn = (id & 1) == 0;
            for (int i = 0; i < 4000; i++)
            {
                int k = i % 128;
                var row = reader.Select<int, byte[]>("t", k);
                Check(row.Exists && row.Key == k, "Missing point key.");
                if (k == 3) Check(row.Value.AsSpan().SequenceEqual(replacement), "Wrong point value.");
                else Check(row.Value.Length == 256 && row.Value[0] == 0, "Point reads crossed rows.");
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
        Check(Task.WaitAll(workers, TimeSpan.FromSeconds(30)), "Point readers stalled.");
    }

    // Run in a separate process before the first DBreeze table is opened.
    internal static void Limited(string root, bool disabled)
    {
        int page = Environment.SystemPageSize;
        long limit = disabled ? 0 : page * 2L;
        AppContext.SetData("DBreeze.MappedReadBudgetBytes", limit);
        string directory = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
        using var a = new DBreezeConfiguration();
        using var b = new DBreezeConfiguration();
        var first = new StorageLayer(Path.Combine(directory, "1"), new TrieSettings(), a);
        var second = new StorageLayer(Path.Combine(directory, "2"), new TrieSettings(), b);
        object Backend(StorageLayer storage) => typeof(StorageLayer).GetField("_tableStorage", Internal).GetValue(storage);
        long Length(StorageLayer storage) => (long)Backend(storage).GetType().GetField("_committedMappedLength", Internal).GetValue(Backend(storage));
        byte[] Read(StorageLayer storage, long address, int count) =>
            (byte[])Backend(storage).GetType().GetMethod("TableReadCommittedPoint", Internal).Invoke(Backend(storage), new object[] {address, count});
        byte[] values = new byte[page * 4];
        new Random(101).NextBytes(values);
        try
        {
            foreach (var storage in new[] { first, second })
            {
                storage.Table_WriteToTheEnd(values);
                storage.Commit();
                foreach (int offset in new[] { 0, page * 2 - 80, page * 3 })
                    Check(Read(storage, 64L + offset, 128).AsSpan().SequenceEqual(values.AsSpan(offset, 128)), "Partial mapping changed a read.");
            }
            Check(Length(first) == limit && Length(second) == 0, "The view budget was not shared.");
        }
        finally { first.Table_Dispose(); }
        try
        {
            Check(Read(second, 64, 128).AsSpan().SequenceEqual(values.AsSpan(0, 128)), "Lost second table.");
            Check(Length(second) == limit, "A waiting table failed to reclaim space.");
        }
        finally { second.Table_Dispose(); }
    }
}
