using DBreeze;
using DBreeze.Exceptions;
using System.Buffers.Binary;
using System.Reflection;

// A new name in one schema cannot claim a file left by another schema.
// A registered name still resolves its own number under the supplied rules.
internal static class OccupiedNumberTests
{
    private static void Put(DBreezeEngine db, int value)
    {
        using var tx = db.GetTransaction();
        tx.Insert("orders", 1, value);
        tx.Commit();
    }

    private static int? Read(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        var row = tx.Select<int, int>("orders", 1);
        return row.Exists ? row.Value : null;
    }

    private static void Reject(DBreezeEngine db)
    {
        try
        {
            Put(db, 93);
            throw new Exception("New name claimed an occupied number.");
        }
        catch (DBreezeException ex) when (ex.GetBaseException() is IOException) { }
        if (!db.DBisOperable || db.Scheme.IfUserTableExists("orders") ||
            db.Scheme.GetTablePathFromTableName("orders") != "")
            throw new Exception("Failed allocation published a name or stopped the engine.");
    }

    internal static void Run(string testRoot)
    {
        string home = Directory.CreateDirectory(Path.Combine(testRoot, "numbers-" + Guid.NewGuid().ToString("N"))).FullName;
        foreach (bool alt in new[] { false, true })
        foreach (bool backup in new[] { false, true })
            Collision(Path.Combine(home, $"{alt}-{backup}"), alt, backup);
        foreach (string suffix in new[] { "", ".rol", ".rhp" })
        {
            string root = Directory.CreateDirectory(Path.Combine(home, "single" + suffix)).FullName;
            string file = Path.Combine(root, "10000001" + suffix);
            File.WriteAllBytes(file, Array.Empty<byte>());
            using (var db = new DBreezeEngine(root))
                Reject(db);
            if (!File.Exists(file) || new FileInfo(file).Length != 0 ||
                Directory.GetFiles(root, "10000001*").Length != 1)
                throw new Exception("Occupied empty file changed: " + suffix);
            LateFile(home, suffix);
        }
        Reopen(home);
        Directory.Delete(home, recursive: true);
    }

    private static void Collision(string root, bool alt, bool backup)
    {
        string folder = Path.Combine(root, alt ? "shared" : "db");
        var first = new DBreezeConfiguration { DBreezeDataFolderName = Path.Combine(root, "original") };
        first.AlternativeTablesLocations.Add("orders", folder);
        using (var db = new DBreezeEngine(first))
            Put(db, 71);
        var saved = Directory.GetFiles(folder, "10000001*").ToDictionary(p => p, File.ReadAllBytes);
        if (saved.Count != 3) throw new Exception("Expected three original files.");

        var second = new DBreezeConfiguration { DBreezeDataFolderName = Path.Combine(root, "db") };
        if (alt) second.AlternativeTablesLocations.Add("orders", folder);
        string archive = Path.Combine(root, "archive");
        if (backup) second.Backup.BackupFolderName = archive;
        using (var db = new DBreezeEngine(second))
            Reject(db);
        using (var db = new DBreezeEngine(second))
        {
            Put(db, 94);
            if (Path.GetFileName(db.Scheme.GetTablePathFromTableName("orders")) != "10000002" || Read(db) != 94)
                throw new Exception("Wrong number on retry.");
        }
        if (saved.Any(f => !File.ReadAllBytes(f.Key).SequenceEqual(f.Value)))
            throw new Exception("The first database was modified.");
        using (var db = new DBreezeEngine(first))
            if (Read(db) != 71) throw new Exception("The first database lost its row.");
        if (backup) CheckArchive(archive);
    }

    private static void CheckArchive(string archive)
    {
        var types = new List<byte>();
        foreach (string p in Directory.GetFiles(archive).OrderBy(p => p))
        {
            var bytes = File.ReadAllBytes(p);
            for (int i = 0; i < bytes.Length;)
            {
                int size = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(i));
                ulong number = BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(i + 4));
                if (size < 9 || size > bytes.Length - i - 4 || number == 10000001)
                    throw new Exception("Invalid backup record or backup of a rejected file.");
                if (number == 10000002) types.Add(bytes[i + 12]);
                i += 4 + size;
            }
        }
        if (types.Count < 2 || types[0] != 5 || types[1] != 0 || types.Count(x => x == 5) != 1)
            throw new Exception("Missing or repeated reset before the first root.");
    }

    private static void LateFile(string home, string suffix)
    {
        var field = typeof(DBreezeEngine).Assembly.GetType("DBreeze.Storage.DurabilityTestHooks", true)
            .GetField("Handler", BindingFlags.Static | BindingFlags.NonPublic);
        if (field == null) return;
        var previous = field.GetValue(null);
        string path = Path.Combine(home, "late" + suffix);
        string file = Path.Combine(path, "10000001" + suffix);
        using var db = new DBreezeEngine(path);
        try
        {
            field.SetValue(null, (Action<string>)(point =>
            {
                if (point == "scheme.create.before-new-files") File.WriteAllText(file, "existing");
            }));
            Reject(db);
        }
        finally { field.SetValue(null, previous); }
        if (File.ReadAllText(file) != "existing") throw new Exception("Late file changed.");
    }

    private static void Reopen(string home)
    {
        string path = Path.Combine(home, "move");
        DBreezeEngine At(string route)
        {
            var c = new DBreezeConfiguration { DBreezeDataFolderName = path };
            if (route != null) c.AlternativeTablesLocations.Add("orders", route);
            return new DBreezeEngine(c);
        }
        using (var db = At(null)) Put(db, 71);
        string copy = Directory.CreateDirectory(Path.Combine(home, "copy")).FullName;
        var saved = Directory.GetFiles(path, "10000001*").ToDictionary(p => p, File.ReadAllBytes);
        foreach (string file in saved.Keys) File.Copy(file, Path.Combine(copy, Path.GetFileName(file)));
        using (var db = At(""))
        {
            if (Read(db) != null) throw new Exception("Memory inherited a disk row.");
            Put(db, 92);
        }
        using (var db = At(copy))
        {
            if (Read(db) != 71) throw new Exception("A copied table did not reopen.");
            Put(db, 93);
        }
        using (var db = At(copy))
            if (Read(db) != 93) throw new Exception("Change was not saved to the copy.");
        if (saved.Any(f => !File.ReadAllBytes(f.Key).SequenceEqual(f.Value)))
            throw new Exception("Reopening elsewhere modified the previous location.");
        using (var db = At(null))
            if (Read(db) != 71) throw new Exception("Original location was overwritten.");
    }
}
