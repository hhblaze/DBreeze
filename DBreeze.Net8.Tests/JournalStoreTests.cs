using System.Text;
using DBreeze;
using DBreeze.Exceptions;
using DBreeze.LianaTrie;
using DBreeze.Storage;

internal static class JournalStoreTests
{
    internal static void Run(string root)
    {
        foreach (bool alternative in new[] { false, true })
        foreach (bool markedFirst in new[] { false, true })
            MissingParticipant(root, alternative, markedFirst);

        ValidateStorage(root);
        LegacyDonor(root);
        FilePlacement(root);
        ClientPlacement(root);
    }

    private static string NewFolder(string root) =>
        Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;

    private static DBreezeConfiguration Options(string path, bool alternate = false, bool memory = true)
    {
        var config = new DBreezeConfiguration { DBreezeDataFolderName = path };
        if (alternate) config.AlternativeTablesLocations.Add("b", Path.Combine(path, "alt"));
        if (memory) config.AlternativeTablesLocations.Add("cache", "");
        return config;
    }

    private static (string a, string b) Seed(string path, bool alternative = false)
    {
        using var db = new DBreezeEngine(Options(path, alternative));
        using var tx = db.GetTransaction();
        tx.SynchronizeTables("a", "b", "cache");
        tx.Insert("a", 1, 7);
        tx.Insert("cache", 1, 42);
        tx.Insert("b", 1, 8);
        tx.Commit();
        return (db.Scheme.GetTablePathFromTableName("a"), db.Scheme.GetTablePathFromTableName("b"));
    }

    private static string Decision(string stores, params string[] names)
    {
        string attribute = stores == null ? "" : $" dbreezeStores=\"{stores}\"";
        return $"<ArrayOfString{attribute}>\n" +
            string.Concat(names.Select(name => $"<string>{name}</string>\n")) + "</ArrayOfString>";
    }

    private static string Write(string home, params string[] decisions)
    {
        string path = Path.Combine(home, "_DBreezeTranJrnl");
        using var cfg = Options(home);
        using var trie = new LTrie(new StorageLayer(path, new TrieSettings(), cfg));
        byte n = 0;
        foreach (string decision in decisions)
        {
            byte[] key = new byte[8];
            key[7] = ++n;
            byte[] value = Encoding.UTF8.GetBytes(decision);
            trie.Add(ref key, ref value);
        }
        trie.Commit();
        return path;
    }

    private static void Reject<T>(DBreezeConfiguration options, string journal, params string[] paths)
        where T : Exception
    {
        var originals = paths.Append(journal).ToDictionary(p => p, File.ReadAllBytes);
        try
        {
            using var db = new DBreezeEngine(options);
            throw new Exception("Recovery accepted an incomplete decision");
        }
        catch (DBreezeException ex) when (ex.GetBaseException() is T) { }
        foreach (var item in originals)
            if (!File.ReadAllBytes(item.Key).SequenceEqual(item.Value))
                throw new Exception("Recovery modified " + item.Key);
    }

    private static void MissingParticipant(string root, bool alternative, bool markedFirst)
    {
        string path = NewFolder(root);
        var (a, b) = Seed(path, alternative);
        string legacy = Decision(null, "a", "b");
        string marked = Decision("DMD", "a", "cache", "b");
        string journal = markedFirst ? Write(path, marked, legacy) : Write(path, legacy, marked);
        string[] paths = [b, b + ".rol", b + ".rhp"];
        foreach (string file in paths) File.Move(file, file + ".saved");

        // A later failure must leave even the first participant untouched.
        byte[] marker = File.ReadAllBytes(a + ".rhp");
        File.WriteAllBytes(a + ".rhp", [128, 0, 0, 0, 0, 0, 0, 1]);
        for (int i = 0; i < 2; i++)
        {
            Reject<FileNotFoundException>(Options(path, alternative), journal, a, a + ".rhp", a + ".rol");
            if (paths.Any(File.Exists)) throw new Exception("Recovery recreated a missing file");
        }
        File.WriteAllBytes(a + ".rhp", marker);
        foreach (string file in paths) File.Move(file + ".saved", file);
        using var db = new DBreezeEngine(Options(path, alternative));
        using var tx = db.GetTransaction();
        if (tx.Select<int, int>("a", 1).Value != 7 || tx.Select<int, int>("b", 1).Value != 8 || tx.Count("cache") != 0)
            throw new Exception("Recovery with a complete copy failed");
    }

    private static void ValidateStorage(string root)
    {
        foreach (string invalid in new[] { "", "D", "DDD", "DX", "MD" })
        {
            string path = NewFolder(root);
            var (a, b) = Seed(path);
            string journal = Write(path, Decision(invalid, "a", "b"));
            Reject<InvalidDataException>(Options(path), journal, a, b);
        }
        string home = NewFolder(root);
        var data = Seed(home);
        string decision = Write(home, Decision("DMD", "a", "cache", "b"));
        Reject<InvalidDataException>(Options(home, memory: false), decision, data.a, data.b);
        var changed = Options(home);
        changed.AlternativeTablesLocations.Add("b", "");
        Reject<InvalidDataException>(changed, decision, data.a, data.b);
        using var db = new DBreezeEngine(Options(home));
    }

    private sealed class ClientLink(DBreeze.Storage.RemoteInstance.RemoteTablesHandler handler)
        : DBreeze.Storage.RemoteInstance.IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] packet) => handler.ParseProtocol(packet);
    }

    private static void ClientPlacement(string root)
    {
        string server = NewFolder(root), first = NewFolder(root), other = NewFolder(root);
        const string module = "module";
        string home = Path.Combine(server, module);
        DBreezeRemoteEngine Client(ClientLink link, string path)
        {
            var cfg = new DBreezeConfiguration
            {
                Storage = DBreezeConfiguration.eStorage.RemoteInstance,
                DBreezeDataFolderName = module, RICommunicator = link
            };
            if (path != null) cfg.AlternativeTablesLocations.Add("orders", path);
            cfg.AlternativeTablesLocations.Add("cache", "");
            return new DBreezeRemoteEngine(cfg);
        }

        string local, remote;
        using (var handler = new DBreeze.Storage.RemoteInstance.RemoteTablesHandler(server))
        using (var db = Client(new ClientLink(handler), first))
        using (var tx = db.GetTransaction())
        {
            tx.SynchronizeTables("orders", "side", "cache");
            tx.Insert("orders", 1, 92);
            tx.Insert("side", 1, 47);
            tx.Insert("cache", 1, 1);
            tx.Commit();
            local = db.Scheme.GetTablePathFromTableName("orders");
            remote = Path.Combine(server, db.Scheme.GetTablePathFromTableName("side"));
        }
        string foreign = Path.Combine(other, Path.GetFileName(local));
        foreach (string ext in new[] { "", ".rol", ".rhp" })
            File.Copy(local + ext, foreign + ext);

        string path = Path.GetFullPath(local);
        if (OperatingSystem.IsWindows()) path = path.ToUpperInvariant();
        string token = "~" + Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(path)));
        string legacy = Decision(null, "side", "cache", "orders");
        string Mark(string files) => legacy.Replace("<ArrayOfString", $"<ArrayOfString dbreezeClientFiles=\"{files}\"");
        string valid = Mark($"{Path.GetFileName(remote)} - {token}");
        string journal = Write(home, legacy, valid);
        // A failure in the last entry must leave the preceding remote marker active.
        string helper = remote + ".rhp";
        byte[] inactive = File.ReadAllBytes(helper);
        File.WriteAllBytes(helper, [128, 0, 0, 0, 0, 0, 0, 1]);

        void Refuse(string clientFolder)
        {
            var files = new[] { local, remote, foreign, journal }
                .SelectMany(p => new[] { p, p + ".rol", p + ".rhp" })
                .Where(File.Exists).ToDictionary(p => p, File.ReadAllBytes);
            try
            {
                using var handler = new DBreeze.Storage.RemoteInstance.RemoteTablesHandler(server);
                using var db = Client(new ClientLink(handler), clientFolder);
                using var tx = db.GetTransaction();
                throw new Exception("Recovery accepted another client file set");
            }
            catch (DBreezeException e) when (e.GetBaseException() is InvalidDataException or FileNotFoundException) { }
            foreach (var file in files)
                if (!File.ReadAllBytes(file.Key).SequenceEqual(file.Value))
                    throw new Exception("Recovery changed " + file.Key);
        }

        Refuse(other);
        Refuse(null);
        Refuse("");
        foreach (string ext in new[] { "", ".rol", ".rhp" })
        {
            string file = local + ext;
            File.Move(file, file + ".saved");
            Refuse(first);
            if (File.Exists(file)) throw new Exception("Missing client file recreated");
            File.Move(file + ".saved", file);
        }
        foreach (string invalid in new[] { Mark(""), Mark("- -"), Mark($"0 - {token}"),
            valid.Replace("<ArrayOfString", "<ArrayOfString dbreezeStores=\"DMD\""),
            valid.Replace("<ArrayOfString", "<ArrayOfString dbreezeFiles=\"1 - 2\"") })
        {
            Write(home, invalid, legacy);
            Refuse(first);
        }
        File.WriteAllBytes(helper, inactive);
        Write(home, valid, legacy);
        using var recovery = new DBreeze.Storage.RemoteInstance.RemoteTablesHandler(server);
        using var restored = Client(new ClientLink(recovery), Path.Combine(first, "."));
        using var read = restored.GetTransaction();
        if (read.Select<int, int>("orders", 1).Value != 92 || read.Select<int, int>("side", 1).Value != 47)
            throw new Exception("Client recovery did not accept the original placement");
    }

    private static void FilePlacement(string root)
    {
        foreach (bool oldFirst in new[] { false, true })
        {
            string path = NewFolder(root);
            var (a, b) = Seed(path);
            string other = Path.Combine(path, "alt");
            var foreign = Seed(other);
            string files = $"{Path.GetFileName(a)} - {Path.GetFileName(b)}";
            string previous = Decision("DMD", "a", "cache", "b");
            string current = previous.Replace("<ArrayOfString", $"<ArrayOfString dbreezeFiles=\"{files}\"");
            string journal = oldFirst ? Write(path, previous, current) : Write(path, current, previous);
            // Both directories contain valid files with the same numbers.
            // A mismatch for the last participant must preserve the first one.
            byte[] helper = File.ReadAllBytes(a + ".rhp");
            File.WriteAllBytes(a + ".rhp", [128, 0, 0, 0, 0, 0, 0, 1]);
            for (int attempt = 0; attempt < 2; attempt++)
                Reject<InvalidDataException>(Options(path, true), journal,
                    a, a + ".rhp", a + ".rol", b, b + ".rhp", foreign.b, foreign.b + ".rhp", foreign.b + ".rol");

            File.WriteAllBytes(a + ".rhp", helper);
            var original = Options(path);
            original.AlternativeTablesLocations.Add("b", Path.Combine(path, "."));
            using var db = new DBreezeEngine(original);
            using var tx = db.GetTransaction();
            if (tx.Select<int, int>("a", 1).Value != 7 || tx.Select<int, int>("b", 1).Value != 8)
                throw new Exception("Recovery did not accept the original files");
        }

        string home = NewFolder(root);
        var pair = Seed(home);
        string first = Path.GetFileName(pair.a), last = Path.GetFileName(pair.b);
        foreach (string invalid in new[] { "", first, $"{first} -", $"{first} x {last}",
            $"{last} - {first}", $"{first} - {last} 7", $"{first} - ~", $"{first} - ../{last}" })
        {
            string payload = Decision("DMD", "a", "cache", "b")
                .Replace("<ArrayOfString", $"<ArrayOfString dbreezeFiles=\"{invalid}\"");
            Reject<InvalidDataException>(Options(home), Write(home, payload), pair.a, pair.b);
        }
        string untyped = Decision(null, "a", "b")
            .Replace("<ArrayOfString", $"<ArrayOfString dbreezeFiles=\"{first} {last}\"");
        Reject<InvalidDataException>(Options(home), Write(home, untyped), pair.a, pair.b);
    }

    private static void LegacyDonor(string root)
    {
        string path = NewFolder(root);
        var (a, b) = Seed(path);
        Write(path, Decision(null, "a", "b"));
        foreach (string file in new[] { b, b + ".rol", b + ".rhp" }) File.Move(file, file + ".saved");
        using var db = new DBreezeEngine(Options(path));
        using var tx = db.GetTransaction();
        if (tx.Select<int, int>("a", 1).Value != 7 || File.Exists(b))
            throw new Exception("Unmarked decision rejected or donor recreated");
    }
}
