using DBreeze;
using DBreeze.Transactions;
using DBreeze.Utils;
using F = DBreeze.Transactions.Transaction.VectorTableParameters<float[]>;
using D = DBreeze.Transactions.Transaction.VectorTableParameters<double[]>;

internal static class NeighborTests
{
    private static void Check(bool ok, string step)
    {
        if (!ok) throw new InvalidOperationException("HNSW neighbors " + step);
    }

    private static int[] Data(int n, int width)
    {
        uint state = (uint)n + 11;
        return Enumerable.Range(0, width).Select(_ =>
        {
            state = unchecked(state * 1664525u + 1013904223);
            return (int)(state >> 16) - 32768;
        }).ToArray();
    }

    // Decode the stored node independently of the search path.
    private static (List<int> Links, HashSet<int> Required, int Level) Read(
        Transaction tx, string table, int bucket, int id)
    {
        var node = typeof(DBreezeEngine).Assembly.GetType("DBreeze.HNSW.SmallWorld`2+NodeDB", true)
            .MakeGenericType(typeof(float[]), typeof(float));
        byte[] raw = tx.Select<byte[], byte[]>(table, 2.ToIndex(bucket, id)).Value;
        var item = node.GetMethod("BiserDecode").Invoke(null, [raw, null]);
        T Get<T>(string property) => (T)node.GetProperty(property).GetValue(item);
        Check(Get<int>("Id") == id, table + " node ID");
        return (Get<List<List<int>>>("Connections")[0],
            Get<Dictionary<int, HashSet<int>>>("ProtectedConnections").GetValueOrDefault(0) ?? [],
            Get<int>("MaxLevel"));
    }

    private static void Verify(Transaction tx, string table, int bucket)
    {
        var nodes = Enumerable.Range(0, 257).Select(i => Read(tx, table, bucket, i)).ToArray();
        int entry = 0;
        for (int i = 0; i < nodes.Length; i++)
        {
            var n = nodes[i];
            Check(n.Links.Distinct().Count() == n.Links.Count && !n.Links.Contains(i), table + " duplicates");
            Check(n.Required.IsSubsetOf(n.Links), table + " dropped protected edge " + i);
            if (n.Level <= nodes[entry].Level) continue;
            Check(n.Required.Contains(entry) && nodes[entry].Required.Contains(i), table + " entry chain");
            entry = i;
        }
        Check(entry > 0 && nodes[entry].Level >= 2, table + " test needs two promotions");
        var seen = new HashSet<int> { entry };
        var queue = new Queue<int>();
        queue.Enqueue(entry);
        while (queue.TryDequeue(out int current))
            foreach (int id in nodes[current].Links)
                if (seen.Add(id)) queue.Enqueue(id);
        Check(seen.Count == nodes.Length, table + " reachability");
    }

    internal static void Run(string root)
    {
        foreach (bool heuristic in new[] { false, true })
        {
            string path = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
            F f = new() { BucketSize = 1, QuantityOfLogicalProcessorToCompute = 1 };
            D d = new() { BucketSize = 1, QuantityOfLogicalProcessorToCompute = 1 };
            if (heuristic)
            {
                f.NeighbourSelection = F.eNeighbourSelectionHeuristic.NeighbourSelectionHeuristic;
                d.NeighbourSelection = D.eNeighbourSelectionHeuristic.NeighbourSelectionHeuristic;
            }
            using (var db = new DBreezeEngine(path))
            using (var tx = db.GetTransaction())
            {
                tx.SynchronizeTables("single", "double", "more", "moreD");
                var ids = Enumerable.Range(0, 257);
                var first = ids.Select(i => ((long)i - 10, Array.ConvertAll(Data(i, 7), x => (float)x))).ToList();
                var second = ids.Select(i => ((long)i - 10, Array.ConvertAll(Data(i, 3), x => (double)x))).ToList();
                tx.VectorsInsert("single", first, f);
                tx.VectorsInsert("double", second, d);
                tx.VectorsInsert("more", [(-150L, new float[7] { 1, 0, 0, 0, 0, 0, 0 })], f);
                tx.VectorsInsert("moreD", [(-150L, new double[] { 1, 0, 0 })], d);
                tx.VectorsInsert("more", first, f);
                tx.VectorsInsert("moreD", second, d);
                tx.Commit();
            }
            using (var db = new DBreezeEngine(path))
            using (var tx = db.GetTransaction())
            {
                Verify(tx, "single", 0);
                Verify(tx, "double", 0);
                Verify(tx, "more", 1);
                Verify(tx, "moreD", 1);
                foreach (var (a, b) in new[] { ("single", "more"), ("double", "moreD") })
                    for (int i = 0; i < 257; i++)
                        Check(Read(tx, a, 0, i).Links.SequenceEqual(Read(tx, b, 1, i).Links), a + " bucket choice");
            }

            // 31 very close peers on one side and one remote peer on the other.
            // Only diversity selection should retain the latter for query node 32.
            f.BucketSize = d.BucketSize = 1000;
            foreach (bool reopen in new[] { false, true })
            {
                string a = "a" + reopen, b = "b" + reopen;
                var points = Enumerable.Range(1, 31).Select(i => ((long)i, new float[] { 1, i * .01f })).ToList();
                points.Add((32, new float[] { 0, -1 }));
                using (var db = new DBreezeEngine(path))
                using (var tx = db.GetTransaction())
                {
                    tx.SynchronizeTables(a, b);
                    if (!reopen) points.Add((33, new float[] { 1, 0 }));
                    tx.VectorsInsert(a, points, f);
                    tx.VectorsInsert(b, points.Select(p => (p.Item1, Array.ConvertAll(p.Item2, x => (double)x))).ToList(), d);
                    tx.Commit();
                }
                if (reopen)
                {
                    using var db = new DBreezeEngine(path);
                    using var tx = db.GetTransaction();
                    tx.SynchronizeTables(a, b);
                    Check(tx.VectorsCount(a, f) == 32 && tx.VectorsCount(b, d) == 32, "reopen");
                    tx.VectorsInsert(a, [(33L, new float[] { 1, 0 })], f);
                    tx.VectorsInsert(b, [(33L, new double[] { 1, 0 })], d);
                    tx.Commit();
                }
                using var reader = new DBreezeEngine(path);
                using var read = reader.GetTransaction();
                foreach (string t in new[] { a, b })
                    Check(Read(read, t, 0, 32).Links.Contains(31) == heuristic, t + " diversity");
            }
        }
    }
}
