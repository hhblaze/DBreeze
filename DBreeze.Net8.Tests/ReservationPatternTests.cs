using DBreeze;
using DBreeze.SchemeInternal;

internal static class ReservationPatternTests
{
    public static void Run(string root)
    {
        List<string>[] sets =
        {
            new(), new() { "orders" }, new() { "other", "orders" },
            new() { "order*", "child$" }, new() { "files#/item", "other", "row" },
            new() { "files1/item", "child1" }, new() { "files2/path", "other", "other" },
            new() { "other*", "files#/item", "orders", "child$" }
        };
        foreach (var first in sets)
        foreach (var second in sets)
        {
            var smaller = first.Count <= second.Count ? first : second;
            var larger = first.Count <= second.Count ? second : first;
            bool expected = smaller.Any(a => larger.Any(b => DbUserTables.PatternsIntersect(a, b)));
            if (DbUserTables.TableNamesIntersect(first, second) != expected)
                throw new InvalidOperationException("Reservation pattern order changed.");
        }

        string path = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
        using var db = new DBreezeEngine(new DBreezeConfiguration
        {
            DBreezeDataFolderName = path,
            Storage = DBreezeConfiguration.eStorage.MEMORY,
            NotifyAhead_WhenWriteTablePossibleDeadlock = true
        });
        foreach (bool useList in new[] { false, true })
        {
            using var tx = db.GetTransaction();
            string[] patterns = { "orders*unused", "files#/item", "child$", "child$", "unique" };
            if (useList) tx.SynchronizeTables((IList<string>)patterns);
            else tx.SynchronizeTables(patterns);
            Array.Fill(patterns, "other");
            foreach (string table in new[] { "orders9", "files2/item", "child1", "unique" })
                tx.Insert(table, useList ? 2 : 1, 11);
            tx.Commit();
        }
        using var read = db.GetTransaction();
        foreach (string table in new[] { "orders9", "files2/item", "child1", "unique" })
            if (read.Count(table) != 2 || read.Select<int, int>(table, 1).Value != 11 ||
                read.Select<int, int>(table, 2).Value != 11)
                throw new InvalidOperationException($"Bad reservation for {table}.");
    }
}
