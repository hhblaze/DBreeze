using DBreeze;
using DBreeze.Storage.RemoteInstance;
using DBreeze.TextSearch;
using DBreeze.Transactions;
using DBreeze.Utils;
using Mode = DBreeze.DBreezeConfiguration.eStorage;

internal static class WabiSuffixTests
{
    private sealed class Loopback(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] request) => handler.ParseProtocol(request);
    }

    internal static void Run(string root)
    {
        foreach (var storage in new[] { Mode.MEMORY, Mode.DISK, Mode.RemoteInstance })
        foreach (bool encrypted in new[] { false, true })
        {
            string path = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
            bool remote = storage == Mode.RemoteInstance;
            using var server = remote ? new RemoteTablesHandler(Path.Combine(path, "server")) : null;
            DBreezeEngine Open()
            {
                var config = new DBreezeConfiguration
                {
                    Storage = storage, DBreezeDataFolderName = remote ? "db" : path,
                    RICommunicator = remote ? new Loopback(server) : null,
                    TextSearchConfig = new DBreezeConfiguration.TextSearchConfiguration
                    {
                        UseTextEncryptor = encrypted,
                        TextEncryptor = new WabiStreamCrypto(new byte[16], new byte[16]),
                        MaximalWordSize = 5, QuantityOfWordsInBlock = 2, MinimalBlockReservInBytes = 128
                    }
                };
                return remote ? new DBreezeRemoteEngine(config) : new DBreezeEngine(config);
            }

            using (var db = Open())
            {
                using (var tx = db.GetTransaction())
                {
                    tx.TextInsert("terms", [1], "", "\uD800ABC keep");
                    tx.TextInsert("terms", [2], "", "x\uDC00yz keep");
                    tx.TextInsert("terms", [3], "", "\uFFFDABC");
                    tx.TextInsert("terms", [4], "🐝ABC", "");
                    tx.TextInsert("terms", [5], "aaaa🐝bb", "");
                    tx.TextInsert("terms", [6], "", "\uD800🐝\uDC00ABC");
                    tx.Commit();

                    tx.TextRemove("terms", [1], "\uD800ABC");
                    tx.Rollback();
                }
                using (var tx = db.GetTransaction())
                {
                    Expect(tx, 1, "\uFFFDabc", "keep");
                    Expect(tx, 4, "🐝abc", "\uFFFDabc", "abc");
                    Expect(tx, 5, "aaaa\uFFFD", "aaa\uFFFD", "aa\uFFFD", "\uFFFDbb");
                    Expect(tx, 6, "\uFFFD🐝\uFFFDabc");
                }
                using (var tx = db.GetTransaction())
                {
                    tx.TextRemove("terms", [1], "\uD800ABC");
                    tx.TextRemove("terms", [2], "x\uDC00yz");
                    tx.TextAppend("terms", [3], "", "\uDC00ABC marker");
                    tx.TextRemove("terms", [3], "\uD800ABC");
                    tx.TextInsert("terms", [4], "", "marker");
                    tx.TextAppend("terms", [4], "🐝ABC", "");
                    tx.TextRemove("terms", [4], "\uDC1Dabc");
                    tx.TextRemove("terms", [5], "\uDC1Dbb");
                    tx.TextAppend("terms", [6], "", "marker");
                    tx.TextInsert("terms", [6], "", "\uD800🐝\uDC00ABC");
                    tx.Commit();
                }
                Verify(db);
            }
            if (storage != Mode.MEMORY)
            {
                using var reopened = Open();
                Verify(reopened);
            }
        }
    }

    private static void Verify(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        Expect(tx, 1, "keep");
        Expect(tx, 2, "keep");
        Expect(tx, 3, "marker");
        Expect(tx, 4, "marker", "🐝abc", "abc");
        Expect(tx, 5, "aaaa\uFFFD", "aaa\uFFFD", "aa\uFFFD");
        Expect(tx, 6, "\uFFFD🐝\uFFFDabc");
        Hits(tx, "marker", 3, 4);
        Hits(tx, "🐝abc", 4);
        Hits(tx, "\uFFFDabc");
        Hits(tx, "x\uDC00yz");
        Hits(tx, "\uFFFDbb");
    }

    private static void Expect(Transaction tx, byte id, params string[] expected)
    {
        var words = tx.TextGetDocumentsSearchables("terms", new HashSet<byte[]> { new[] { id } }).Single().Value;
        if (!words.SetEquals(expected))
            throw new InvalidOperationException($"Unexpected WABI terms for {id}: {string.Join(", ", words)}");
    }

    private static void Hits(Transaction tx, string word, params byte[] expected)
    {
        var ids = tx.TextSearch("terms").BlockOr("", word).GetDocumentIDs().Select(id => id.Single()).Order();
        if (!ids.SequenceEqual(expected))
            throw new InvalidOperationException($"Unexpected WABI matches for {word}");
    }
}
