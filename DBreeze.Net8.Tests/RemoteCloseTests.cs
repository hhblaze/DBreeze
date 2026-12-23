using DBreeze;
using DBreeze.Deployment;
using DBreeze.Exceptions;
using DBreeze.Storage;
using DBreeze.Storage.RemoteInstance;
using System.Reflection;
using System.Text;

internal static class RemoteCloseTests
{
    private sealed class Link(RemoteTablesHandler server) : IRemoteInstanceCommunicator
    {
        private readonly Dictionary<ulong, string> files = new();
        public string FailOn;
        public int Attempts;

        public byte[] Send(byte[] packet)
        {
            byte[] result = server.ParseProtocol(packet);
            if (packet[1] == 1)
                files[BitConverter.ToUInt64(result, 1)] = Encoding.UTF8.GetString(packet, 6, packet.Length - 6);
            if (packet[1] == 2 && files[BitConverter.ToUInt64(packet, 2)] == FailOn && ++Attempts == 1)
            {
                if (result.Length != 1 || result[0] != 1)
                    throw new Exception("Test requires a successful Close on the server.");
                throw new IOException("Missing Close reply");
            }
            return result;
        }
    }

    private static DBreezeConfiguration Config(IRemoteInstanceCommunicator transport) => new()
    {
        Storage = DBreezeConfiguration.eStorage.RemoteInstance,
        DBreezeDataFolderName = "db",
        RICommunicator = transport
    };

    internal static void Run(string testRoot)
    {
        string root = Directory.CreateDirectory(Path.Combine(testRoot, "close-" + Guid.NewGuid().ToString("N"))).FullName;
        RepeatedDispose(Path.Combine(root, "repeat"));
        foreach (byte command in new byte[] { 1, 2 })
        foreach (bool before in new[] { true, false })
            Disconnect(Path.Combine(root, $"disconnect-{command}-{before}"), command, before);
        SchemaChange(Path.Combine(root, "delete"), false, "source");
        SchemaChange(Path.Combine(root, "source"), true, "source");
        SchemaChange(Path.Combine(root, "target"), true, "target");
        Directory.Delete(root, recursive: true);
    }

    private sealed class Interrupt(Func<byte[], byte[]> process, byte command = 0, bool before = false)
        : IRemoteInstanceCommunicator
    {
        public int Attempts;

        public byte[] Send(byte[] packet)
        {
            if (packet[1] != command || ++Attempts != 1)
                return process(packet);
            if (!before && process(packet)[0] != 1)
                throw new Exception("Expected a successful server command.");
            throw new IOException("Interrupted delivery");
        }
    }

    private static void Disconnect(string folder, byte command, bool before)
    {
        using var host = new RemoteTableConnections(folder);
        using var a = host.Connect();
        using var b = host.Connect();
        using var other = Config(new Interrupt(b.ParseProtocol));
        var peer = new StorageLayer("42", new TrieSettings(), other);
        var link = new Interrupt(a.ParseProtocol, command, before);
        using var config = Config(link);
        try
        {
            var first = new StorageLayer("42", new TrieSettings(), config);
            first.Table_Dispose();
            throw new Exception("Missing communication failure.");
        }
        catch (Exception ex) when (ex.GetBaseException() is IOException { Message: "Interrupted delivery" }) { }

        a.Dispose();
        a.Dispose();
        if (link.Attempts != 1 || peer.Table_Read(true, 0, 1).Length != 1)
            throw new Exception("Disconnect interfered with another reader.");
        peer.Table_Dispose();
        // Keep the host alive so a leaked opening cannot be hidden by server shutdown.
        foreach (string suffix in new[] { "", ".rol", ".rhp" })
            using (File.Open(Path.Combine(folder, "42" + suffix), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
    }

    private static void RepeatedDispose(string folder)
    {
        using var handler = new RemoteTablesHandler(folder);
        var link = new Link(handler) { FailOn = Path.Combine("db", "42") };
        using var config = Config(link);
        var first = new StorageLayer(link.FailOn, new TrieSettings(), config);
        var second = new StorageLayer(link.FailOn, new TrieSettings(), config);
        try
        {
            first.Table_Dispose();
            throw new Exception("Lost reply was not reported.");
        }
        catch (IOException ex) when (ex.Message == "Missing Close reply") { }

        first.Table_Dispose();
        if (link.Attempts != 1 || second.Table_Read(true, 0, 1).Length != 1)
            throw new Exception("Repeated Close consumed another reader's opening.");
        second.Table_Dispose();
        if (link.Attempts != 2)
            throw new Exception("Final Close was skipped.");
    }

    private static void SchemaChange(string folder, bool rename, string failingTable)
    {
        using var handler = new RemoteTablesHandler(folder);
        var link = new Link(handler);
        void Check(DBreezeEngine db)
        {
            using var tx = db.GetTransaction();
            if (tx.Select<int, int>("source", 1).Value != 101 || tx.Select<int, int>("target", 2).Value != 202)
                throw new Exception("Schema changed after an unconfirmed Close.");
        }

        using (var db = new DBreezeRemoteEngine(Config(link)))
        {
            // Keep the handle under test open independently of the idle timer.
            typeof(Scheme).GetField("AutoCloseOpenTables", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(db.Scheme, false);
            using (var tx = db.GetTransaction())
            {
                tx.SynchronizeTables("source", "target");
                tx.Insert("source", 1, 101);
                tx.Insert("target", 2, 202);
                tx.Commit();
            }

            link.FailOn = db.Scheme.GetTablePathFromTableName(failingTable);
            try
            {
                if (rename)
                    db.Scheme.RenameTable("source", "target");
                else
                    db.Scheme.DeleteTable("source");
                throw new Exception("Schema operation did not report the failed Close.");
            }
            catch (DBreezeException ex) when (ex.InnerException is IOException { Message: "Missing Close reply" }) { }
            if (link.Attempts != 1)
                throw new Exception("Unexpected number of Close requests.");
            Check(db);
        }
        using var reopened = new DBreezeRemoteEngine(Config(link));
        Check(reopened);
    }
}
