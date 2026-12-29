using DBreeze;
using DBreeze.TextBM25;

// The caller pauses writes to Articles or supplies a frozen copy.
// Keys in this example are stable non-negative Int64 document IDs.
internal static class MigrationExample
{
    private static BM25Document Article(long id, string body) =>
        new() { Id = id, Text = new() { ["body"] = body } };

    private static void Migrate(DBreezeEngine db)
    {
        using (var setup = db.GetTransaction())
        {
            setup.TextBM25Create("ArticlesBM25", new BM25Definition());
            setup.Commit();
        }
        long? bookmark = null;
        while (true)
        {
            BM25Document[] batch;
            using (var read = db.GetTransaction())
            {
                read.ValuesLazyLoadingIsOn = false;
                var rows = bookmark.HasValue
                    ? read.SelectForwardStartFrom<long, string>("Articles", bookmark.Value, false)
                    : read.SelectForward<long, string>("Articles");
                batch = rows.Take(1000).Select(r => Article(r.Key, r.Value ?? "")).ToArray();
            }
            if (batch.Length == 0) break;
            using var tx = db.GetTransaction();
            tx.TextBM25InsertBatch("ArticlesBM25", batch);
            tx.Commit();
            bookmark = batch[^1].Id;
        }
        using var check = db.GetTransaction();
        if (check.TextBM25Verify("ArticlesBM25").Count != check.Count("Articles"))
            throw new InvalidDataException("Import count mismatch");
    }

    internal static void Run()
    {
        using var db = new DBreezeEngine(new DBreezeConfiguration { Storage = DBreezeConfiguration.eStorage.MEMORY });
        using (var tx = db.GetTransaction())
        {
            for (long id = 0; id < 1003; id++) tx.Insert("Articles", id, $"Manual {id}");
            tx.Commit();
        }
        Migrate(db);
        using (var tx = db.GetTransaction())
        {
            tx.SynchronizeTables("Articles", "ArticlesBM25");
            tx.Insert("Articles", 42L, "Pump GF");
            tx.TextBM25Insert("ArticlesBM25", Article(42, "Pump GF"));
            tx.Commit();
        }
        using var reader = db.GetTransaction();
        var result = reader.TextBM25Search("ArticlesBM25", new BM25Query { Text = "GF" });
        if (result.Items.Single().Id != 42) throw new InvalidDataException("Unexpected hit");
        Console.WriteLine("PASS import across two pages, then update both tables");
    }
}
