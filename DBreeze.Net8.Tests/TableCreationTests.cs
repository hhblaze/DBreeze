using DBreeze;
using DBreeze.Exceptions;
using DBreeze.Storage.RemoteInstance;
using System.Text;
using Mode = DBreeze.DBreezeConfiguration.eStorage;

internal static class TableCreationTests
{
    private static void Check(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }

    private static void Write(DBreezeEngine db, string name, int value)
    {
        using var tx = db.GetTransaction();
        tx.Insert(name, 1, value);
        tx.Commit();
    }

    private static void Verify(DBreezeEngine db, string name, int expected)
    {
        using var tx = db.GetTransaction();
        var row = tx.Select<int, int>(name, 1);
        Check(row.Exists && row.Value == expected, "Wrong value in " + name);
    }

    private static string Number(DBreezeEngine db, string name) =>
        Path.GetFileName(db.Scheme.GetTablePathFromTableName(name));

    private static void AssertAbsent(DBreezeEngine db)
    {
        Check(!db.Scheme.IfUserTableExists("z"), "Failed creation published the name.");
        Check(db.Scheme.GetUserTableNamesStartingWith("z").Count == 0, "Failed name in enumeration.");
        Check(Number(db, "z") == "", "Failed creation published a path.");
    }

    private static void FailedInsert(DBreezeEngine db, Type inner)
    {
        using var tx = db.GetTransaction();
        try { tx.Insert("z", 1, 90); }
        catch (DBreezeException e) when (e.InnerException?.GetType() == inner)
        {
            try { tx.Rollback(); }
            catch (DBreezeException absent) when (absent.Message == "Transaction doesn't exist anymore!") { return; }
            throw new Exception("Failed transaction was still registered.");
        }
        throw new Exception("Insert should have failed.");
    }

    internal static void LocalCreation(string testRoot)
    {
        string home = Directory.CreateDirectory(Path.Combine(testRoot, "new-" + Guid.NewGuid().ToString("N"))).FullName;
        foreach (string kind in new[] { "file", "value", "dictionary", "busy", "directory" })
        {
            string path = Directory.CreateDirectory(Path.Combine(home, kind)).FullName;
            string marker = Path.Combine(home, kind + ".data");
            File.WriteAllBytes(marker, new byte[] { 99 });
            var cfg = new DBreezeConfiguration { DBreezeDataFolderName = path };
            bool busy = kind == "busy";
            using (var db = new DBreezeEngine(cfg))
            {
                Write(db, "seed", 7);
                if (kind == "file") cfg.AlternativeTablesLocations["z"] = marker;
                if (kind == "value") cfg.AlternativeTablesLocations["z"] = null;
                if (kind == "dictionary") cfg.AlternativeTablesLocations = null;
                if (kind == "directory") Directory.CreateDirectory(Path.Combine(path, "10000002.rhp"));

                using (var locked = busy ? File.Open(Path.Combine(path, "10000002.rol"),
                    FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None) : null)
                {
                    FailedInsert(db, kind switch
                    {
                        "value" => typeof(ArgumentNullException),
                        "dictionary" => typeof(ArgumentNullException),
                            _ => typeof(IOException)
                    });
                }

                cfg.AlternativeTablesLocations = new Dictionary<string, string>();
                Check(db.DBisOperable && File.ReadAllBytes(marker).SequenceEqual(new byte[] { 99 }), kind);
                AssertAbsent(db);
                Verify(db, "seed", 7);
                if (kind == "directory")
                {
                    Check(!File.Exists(Path.Combine(path, "10000002")), "Occupied companion caused partial creation.");
                    Directory.Delete(Path.Combine(path, "10000002.rhp"));
                }
            }

            using (var next = new DBreezeEngine(path))
            {
                AssertAbsent(next);
                Write(next, "next", 8);
                Check(Number(next, "next") == (busy || kind == "directory" ? "10000003" : "10000002"), "Incorrect reservation " + kind);
                Write(next, "z", 9);
            }
            using var reopened = new DBreezeEngine(path);
            Verify(reopened, "seed", 7);
            Verify(reopened, "next", 8);
            Verify(reopened, "z", 9);
        }
        Directory.Delete(home, recursive: true);
    }

    private sealed class Link(RemoteTablesHandler server, string mode) : IRemoteInstanceCommunicator
    {
        internal readonly ManualResetEventSlim Paused = new(false), Resume = new(false);
        internal bool Active;
        internal int Opens, Closes;
        private ulong schema, table;
        private int markers;

        public byte[] Send(byte[] packet)
        {
            int cmd = packet[1];
            string name = cmd == 1 ? Path.GetFileName(Encoding.UTF8.GetString(packet, 6, packet.Length - 6)) : null;
            ulong id = cmd == 1 ? 0 : BitConverter.ToUInt64(packet, 2);
            bool opening = Active && name == "10000002";
            if (opening)
            {
                Opens++;
                if (mode == "pause")
                {
                    Paused.Set();
                    Check(Resume.Wait(15000), "Timed out waiting for listing.");
                }
            }
            if (Active && cmd == 2 && id == table) Closes++;
            if (Active && cmd == 7 && id == table && mode == "root")
                throw new IOException("Root read failed");
            bool marker = Active && cmd == 6 && id == schema &&
                packet.AsSpan(19).SequenceEqual(new byte[] { 128, 0, 0, 0, 0, 0, 0, 0 });
            if (marker && mode == "before" + ++markers) throw new IOException("Missing schema request");

            byte[] reply = server.ParseProtocol(packet);
            if (cmd == 1 && reply.Length == 33)
            {
                if (name == "_DBreezeSchema") schema = BitConverter.ToUInt64(reply, 1);
                if (opening) table = BitConverter.ToUInt64(reply, 1);
            }
            if ((opening && mode == "open") || (marker && mode == "after" + markers))
                throw new IOException("Missing reply");
            return reply;
        }
    }

    internal static void RemoteCreation(string testRoot)
    {
        string home = Directory.CreateDirectory(Path.Combine(testRoot, "new-remote-" + Guid.NewGuid().ToString("N"))).FullName;
        foreach (string mode in new[] { "channel", "open", "root", "before1", "after1", "before2", "after2", "pause" })
        {
            string path = Path.Combine(home, mode);
            bool uncertain = mode.StartsWith("before") || mode.StartsWith("after");
            bool published = mode is "after2" or "pause";
            using (var server = new RemoteTablesHandler(path))
            {
                var link = new Link(server, mode);
                var cfg = new DBreezeConfiguration { Storage = Mode.RemoteInstance, DBreezeDataFolderName = "db", RICommunicator = link };
                using var db = new DBreezeRemoteEngine(cfg);
                Write(db, "seed", 7);
                link.Active = true;
                if (mode == "channel") cfg.RICommunicator = null;
                if (mode == "pause")
                {
                    Task worker = Task.Run(() => Write(db, "z", 90));
                    try
                    {
                        Check(link.Paused.Wait(10000), "Open was not requested.");
                        Check(db.Scheme.GetUserTableNamesStartingWith("z").Count == 0, "Name visible during Open.");
                    }
                    finally { link.Resume.Set(); }
                    worker.GetAwaiter().GetResult();
                    Verify(db, "z", 90);
                }
                else
                {
                    try { Write(db, "z", 90); throw new Exception("Creation should have failed."); }
                    catch (DBreezeException) { }
                    cfg.RICommunicator = link;
                    Check(db.DBisOperable != uncertain, "Unexpected operability " + mode);
                    if (!uncertain) AssertAbsent(db);
                    Check(link.Opens == (mode is "channel" or "before1" or "after1" ? 0 : 1), "Unexpected Open " + mode);
                    Check(link.Closes == (mode is "root" or "before2" or "after2" ? 1 : 0), "Unexpected Close " + mode);
                }
            }

            using (var server = new RemoteTablesHandler(path))
            using (var db = new DBreezeRemoteEngine(new DBreezeConfiguration
                { Storage = Mode.RemoteInstance, DBreezeDataFolderName = "db", RICommunicator = new Link(server, "") }))
            {
                Verify(db, "seed", 7);
                if (!published) AssertAbsent(db);
                else
                {
                    Check(Number(db, "z") == "10000002", "Missing committed name.");
                    using var read = db.GetTransaction();
                    Check(read.Count("z") == (mode == "pause" ? 1UL : 0UL), "Unexpected content.");
                }
                Write(db, "next", 8);
                Check(Number(db, "next") == (mode is "channel" or "before1" ? "10000002" : "10000003"), mode);
                Write(db, "z", 9);
                Verify(db, "next", 8);
                Verify(db, "z", 9);
            }
        }
        Directory.Delete(home, recursive: true);
    }
}
