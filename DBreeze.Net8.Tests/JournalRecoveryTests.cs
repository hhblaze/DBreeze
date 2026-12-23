using System.Buffers.Binary;
using System.Reflection;
using System.Text;
using DBreeze;
using DBreeze.Deployment;
using DBreeze.Exceptions;
using DBreeze.LianaTrie;
using DBreeze.Storage;
using DBreeze.Transactions;

internal static class JournalRecoveryTests
{
    internal static void Run(string root)
    {
        foreach (bool separate in new[] { false, true })
            MissingName(Path.Combine(root, Guid.NewGuid().ToString("N")), separate);
        ForeignJournal(Path.Combine(root, Guid.NewGuid().ToString("N")));
        RegisteredRollbackMarker(Path.Combine(root, Guid.NewGuid().ToString("N")));
    }

    private static void RegisteredRollbackMarker(string home)
    {
        var placement = new VerifiedDiskPlacement(home, []);
        placement.CreateRegistered();
        string file;
        using (var seed = placement.OpenRegistered(home, []))
        {
            using var tx = seed.GetTransaction();
            tx.Insert("a", 1, 72);
            tx.Commit();
            file = seed.Scheme.GetTablePathFromTableName("a");
        }

        // Represent a prepared 71 -> 72 change. Losing the last byte of
        // the length 11 used to make this look like a completed transaction.
        byte[] data = File.ReadAllBytes(file);
        int start = data.AsSpan().IndexOf(new byte[] { 128, 0, 0, 1, 128, 0, 0, 72 });
        if (start < 0) throw new Exception("Missing prepared value.");
        byte[] undo = new byte[11];
        undo[0] = 1;
        BinaryPrimitives.WriteInt32BigEndian(undo.AsSpan(2), start + 7);
        undo[9] = 1;
        undo[10] = 71;
        byte[] marker = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(marker, long.MinValue + undo.Length);

        int Read()
        {
            using var db = placement.OpenRegistered(home, []);
            using var tx = db.GetTransaction();
            return tx.Select<int, int>("a", 1).Value;
        }

        File.WriteAllBytes(file + ".rol", undo);
        for (int length = 1; length < marker.Length; length++)
        {
            byte[] prefix = marker[..length];
            File.WriteAllBytes(file + ".rhp", prefix);
            try
            {
                _ = Read();
                throw new Exception("A short marker published the prepared row.");
            }
            catch (Exception ex) when (ex.GetBaseException() is InvalidDataException) { }
            if (!File.ReadAllBytes(file).SequenceEqual(data) ||
                !File.ReadAllBytes(file + ".rol").SequenceEqual(undo) ||
                !File.ReadAllBytes(file + ".rhp").SequenceEqual(prefix))
                throw new Exception("Opening a short marker modified the table.");
        }
        // A complete marker still needs every active record. A failed
        // open must not replay a prefix or clear the decision on disk.
        void IncompleteLog(byte[] log, long end)
        {
            byte[] pointer = new byte[8];
            BinaryPrimitives.WriteInt64BigEndian(pointer, long.MinValue ^ end);
            File.WriteAllBytes(file + ".rol", log);
            File.WriteAllBytes(file + ".rhp", pointer);
            try
            {
                _ = Read();
                throw new Exception("Incomplete rollback was accepted.");
            }
            catch (Exception ex) when (ex.GetBaseException() is InvalidDataException) { }
            if (!File.ReadAllBytes(file).SequenceEqual(data) ||
                !File.ReadAllBytes(file + ".rol").SequenceEqual(log) ||
                !File.ReadAllBytes(file + ".rhp").SequenceEqual(pointer))
                throw new Exception("Incomplete rollback modified the table.");
        }
        foreach (int length in new[] { 0, 1, 9, 10 })
            IncompleteLog(undo[..length], undo.Length);
        IncompleteLog(undo, -1);
        IncompleteLog(undo, long.MinValue);
        IncompleteLog(undo, undo.Length - 1);
        IncompleteLog([.. undo, 1], undo.Length + 1);
        byte[] pastEnd = (byte[])undo.Clone();
        BinaryPrimitives.WriteInt32BigEndian(pastEnd.AsSpan(2), data.Length);
        IncompleteLog(pastEnd, pastEnd.Length);

        // Space past the active range can belong to a prior transaction.
        File.WriteAllBytes(file + ".rol", [.. undo, 1]);
        File.WriteAllBytes(file + ".rhp", marker);
        if (Read() != 71 || Read() != 71) throw new Exception("Restored marker did not roll back.");

        // A confirmed participant must keep 72 even with a short marker.
        File.WriteAllBytes(file, data);
        File.WriteAllBytes(file + ".rol", undo[..1]);
        File.WriteAllBytes(file + ".rhp", marker[..7]);
        using (var options = new DBreezeConfiguration { DBreezeDataFolderName = home })
        using (var journal = new LTrie(new StorageLayer(Path.Combine(home, "_DBreezeTranJrnl"), new TrieSettings(), options)))
        {
            byte[] key = [0, 0, 0, 0, 0, 0, 0, 1];
            byte[] value = Encoding.UTF8.GetBytes("<ArrayOfString dbreezeStores=\"D\"><string>a</string></ArrayOfString>");
            journal.Add(ref key, ref value);
            journal.Commit();
        }
        if (Read() != 72 || Read() != 72 ||
            BinaryPrimitives.ReadInt64BigEndian(File.ReadAllBytes(file + ".rhp")) != long.MinValue)
            throw new Exception("A short marker superseded the commit decision.");
    }

    private static void MissingName(string home, bool separate)
    {
        DBreezeConfiguration Options()
        {
            var options = new DBreezeConfiguration { DBreezeDataFolderName = home };
            options.AlternativeTablesLocations.Add("cache", "");
            if (separate) options.AlternativeTablesLocations.Add("b", Path.Combine(home, "other"));
            return options;
        }

        string path, second;
        using (var db = new DBreezeEngine(Options()))
        {
            using var tx = db.GetTransaction();
            tx.SynchronizeTables("a", "cache");
            tx.Insert("a", 1, 7);
            tx.Insert("cache", 1, 5);
            tx.Commit();
            path = db.Scheme.GetTablePathFromTableName("a");
        }

        var schema = new[] { "", ".rol", ".rhp" }.Select(ext => Path.Combine(home, "_DBreezeSchema" + ext)).ToArray();
        byte[][] earlier = schema.Select(File.ReadAllBytes).ToArray();
        using (var db = new DBreezeEngine(Options()))
        {
            using var tx = db.GetTransaction();
            tx.Insert("b", 1, 8);
            tx.Commit();
            second = db.Scheme.GetTablePathFromTableName("b");
        }
        byte[][] complete = schema.Select(File.ReadAllBytes).ToArray();

        // Simulate the prepared write 3 -> 7. A normal open would undo it.
        int pos = File.ReadAllBytes(path).AsSpan().IndexOf(new byte[] { 128, 0, 0, 1, 128, 0, 0, 7 });
        if (pos < 0) throw new Exception("Missing fixture value");
        byte[] undo = new byte[11];
        undo[0] = 1;
        BinaryPrimitives.WriteInt32BigEndian(undo.AsSpan(2), pos + 7);
        undo[9] = 1;
        undo[10] = 3;
        byte[] marker = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(marker, long.MinValue + undo.Length);
        File.WriteAllBytes(path + ".rol", undo);
        File.WriteAllBytes(path + ".rhp", marker);

        string journal = Path.Combine(home, "_DBreezeTranJrnl");
        using (var options = Options())
        using (var trie = new LTrie(new StorageLayer(journal, new TrieSettings(), options)))
        {
            void Write(byte id, string names)
            {
                byte[] key = new byte[8];
                key[7] = id;
                byte[] payload = Encoding.UTF8.GetBytes("<ArrayOfString>" + names + "</ArrayOfString>");
                trie.Add(ref key, ref payload);
            }
            const string first = "<string>a</string><string>cache</string>";
            const string last = "<string>b</string>";
            Write(1, separate ? first : first + last);
            if (separate) Write(2, "<string>a</string>" + last);
            trie.Commit();
        }
        for (int i = 0; i < schema.Length; i++) File.WriteAllBytes(schema[i], earlier[i]);
        var decision = File.ReadAllBytes(journal);
        for (int retry = 0; retry < 2; retry++)
        {
            try
            {
                using var db = new DBreezeEngine(Options());
                throw new Exception("A missing journal participant was silently skipped");
            }
            catch (DBreezeException ex) when (ex.GetBaseException() is InvalidDataException cause &&
                cause.Message.Contains("'b'")) { }

            if (!File.ReadAllBytes(path + ".rhp").SequenceEqual(marker) ||
                !File.ReadAllBytes(journal).SequenceEqual(decision))
                throw new Exception("An incomplete schema consumed a participant or decision");
        }

        for (int i = 0; i < schema.Length; i++) File.WriteAllBytes(schema[i], complete[i]);

        // The schema alone cannot prove that b still has a root. Even if b
        // belongs to the next decision, a must retain its rollback marker.
        var saved = File.ReadAllBytes(second);
        var helper = File.ReadAllBytes(second + ".rhp");
        var rollback = File.ReadAllBytes(second + ".rol");
        foreach (int length in new[] { -1, 0, 1, 63 })
        {
            if (length < 0) File.Move(second, second + ".saved");
            else File.WriteAllBytes(second, saved[..length]);
            try
            {
                using var db = new DBreezeEngine(Options());
                throw new Exception($"Missing or short journal participant accepted at length {length}");
            }
            catch (DBreezeException ex) when (length < 0
                ? ex.GetBaseException() is FileNotFoundException
                : ex.GetBaseException() is InvalidDataException) { }

            if (!File.ReadAllBytes(journal).SequenceEqual(decision) ||
                !File.ReadAllBytes(path + ".rhp").SequenceEqual(marker) ||
                !File.ReadAllBytes(second + ".rhp").SequenceEqual(helper) ||
                !File.ReadAllBytes(second + ".rol").SequenceEqual(rollback) ||
                (length < 0 ? File.Exists(second) : !File.ReadAllBytes(second).SequenceEqual(saved[..length])))
                throw new Exception("Recovery modified a file before validating all participant roots");
        }
        File.Move(second + ".saved", second, overwrite: true);

        // A single on-disk marker belongs to a table, even if several
        // decisions mention it. Count the distinct participants in hook builds.
        var hook = typeof(DBreezeEngine).Assembly.GetType("DBreeze.Storage.DurabilityTestHooks", true)
            .GetField("Handler", BindingFlags.Static | BindingFlags.NonPublic);
        var previous = hook?.GetValue(null);
        int finalized = 0;
        try
        {
            hook?.SetValue(null, (Action<string>)(point =>
            {
                if (point == "journal.recovery-participant-finalized") finalized++;
            }));
            using var db = new DBreezeEngine(Options());
            using var tx = db.GetTransaction();
            if (tx.Select<int, int>("a", 1).Value != 7 || tx.Select<int, int>("b", 1).Value != 8 ||
                tx.Count("cache") != 0)
                throw new Exception("Recovery did not honor the complete schema");
            if (hook != null && finalized != 3)
                throw new Exception($"Expected three distinct participants, finalized {finalized}");
        }
        finally { hook?.SetValue(null, previous); }
        if (new FileInfo(journal).Length != 64 || BinaryPrimitives.ReadInt64BigEndian(File.ReadAllBytes(path + ".rhp")) != long.MinValue)
            throw new Exception("Committed recovery left an active decision or rollback");
    }

    private static void ForeignJournal(string home)
    {
        var config = new DBreezeConfiguration
        {
            DBreezeDataFolderName = home,
            Storage = DBreezeConfiguration.eStorage.MEMORY
        };
        using var owner = new DBreezeEngine(config);
        using (new TransactionsJournal(owner)) { }
        try
        {
            config.Storage = DBreezeConfiguration.eStorage.DISK;
            throw new Exception("A memory owner accepted a disk journal route");
        }
        catch (InvalidOperationException) { }
        if (config.Storage != DBreezeConfiguration.eStorage.MEMORY)
            throw new Exception("The rejected storage change was applied");
        using (new TransactionsJournal(owner)) { }

        if (Directory.Exists(home) || !owner.DBisOperable)
            throw new Exception("A rejected journal affected its owner or touched the disk");
        using var tx = owner.GetTransaction();
        tx.Insert("a", 1, 7);
        tx.Commit();
    }
}
