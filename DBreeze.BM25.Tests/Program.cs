using DBreeze;
using DBreeze.TextBM25;
using DBreeze.Transactions;
using System.Text;
using System.Text.Json;

if (args is ["--migration"])
{
    MigrationExample.Run();
    return;
}

if (args is ["--concurrency", var testRoot])
{
    ConcurrentSearch.CheckBoth(testRoot);
    return;
}

Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
using var db = args.Length == 0
    ? new DBreezeEngine(new DBreezeConfiguration { Storage = DBreezeConfiguration.eStorage.MEMORY })
    : Environment.GetEnvironmentVariable("BM25_AUDIT_SORT_BYTES") is { } bytes
        ? new DBreezeEngine(new DBreezeConfiguration { DBreezeDataFolderName = args[0], BM25SortBufferSize = long.Parse(bytes) })
        : new DBreezeEngine(args[0]);

if (args is [_, "--exit-at" or "--io-error-at", var phase])
{
    var hook = typeof(DBreezeEngine).Assembly.GetType("DBreeze.Storage.DurabilityTestHooks")
        ?.GetField("Handler", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
        ?? throw new InvalidOperationException("This test requires DBreezeDurabilityTestHooks=true.");
    hook.SetValue(null, (Action<string>)(point =>
    {
        if (point != phase) return;
        if (args[1] == "--io-error-at") throw new IOException("Injected journal write error");
        Environment.Exit(86);
    }));
}

while (Console.ReadLine() is { } line)
{
    try
    {
        using var request = JsonDocument.Parse(line);
        var root = request.RootElement;
        using var tx = db.GetTransaction();
        if (root.TryGetProperty("reserve", out var names) && names.GetArrayLength() > 0)
            tx.SynchronizeTables(names.Deserialize<string[]>());
        var result = root.GetProperty("ops").EnumerateArray().Select(cmd => Run(tx, cmd)).ToList();
        if (args is [_, "--exit-before-decision"]) Environment.Exit(81);
        if (root.TryGetProperty("commit", out var commit) && commit.GetBoolean()) tx.Commit();
        else tx.Rollback();
        if (args is [_, "--exit-after-decision"]) Environment.Exit(82);
        Console.WriteLine(JsonSerializer.Serialize(result, options));
    }
    catch (Exception e)
    {
        Console.WriteLine(JsonSerializer.Serialize(new { error = e.Message }));
    }
}

object Run(Transaction tx, JsonElement cmd)
{
    var t = cmd.TryGetProperty("table", out var name) ? name.GetString() : "";
    cmd.TryGetProperty("data", out var d);
    switch (cmd.GetProperty("op").GetString())
    {
        case "tokenize": return BM25.Tokenize(d.GetString());
        case "rrf":
            return BM25.FuseRRF(d.GetProperty("lists").Deserialize<RRFChannel[]>(options),
            d.GetProperty("allowed").Deserialize<HashSet<long>>(), d.GetProperty("c").GetInt32(), d.GetProperty("limit").GetInt32());
        case "create": tx.TextBM25Create(t, d.Deserialize<BM25Definition>(options)); break;
        case "put": tx.TextBM25InsertBatch(t, d.Deserialize<BM25Document[]>(options)); break;
        case "delete": tx.TextBM25RemoveBatch(t, d.Deserialize<long[]>()); break;
        case "put_deferred": tx.TextBM25InsertBatch(t, d.Deserialize<BM25Document[]>(options), true); break;
        case "delete_deferred": tx.TextBM25RemoveBatch(t, d.Deserialize<long[]>(), true); break;
        case "wabi_put": tx.TextInsert(t, [7], fullMatchWords: "known", deferredIndexing: true); break;
        case "wabi_count": return tx.TextSearch(t).BlockOr("", "known").GetDocumentIDs().Count();
        case "pending": return tx.TextBM25Pending(t);
        case "stats": return tx.TextBM25Stats(t);
        case "summary": return tx.TextBM25VerifySummary(t);
        case "verify": return tx.TextBM25Verify(t);
        case "rebuild": tx.TextBM25Rebuild(t, d.ValueKind == JsonValueKind.String ? d.GetString() : null); break;
        case "compact": return tx.TextBM25Compact(t);
        case "text": return tx.TextBM25Search(t, d.Deserialize<BM25Query>(options));
        case "vector": return tx.TextVectorSearch(t, d.Deserialize<BM25Query>(options));
        case "hybrid": return tx.TextHybridRRFSearch(t, d.Deserialize<BM25Query>(options));
        case "insert": tx.Insert(t, d.GetProperty("key").GetInt64(), d.GetProperty("value").GetString()); break;
        case "select": return tx.Select<long, string>(t, d.GetInt64()).Value;
        default: throw new ArgumentException("unknown operation");
    }
    return null;
}
