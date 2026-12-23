using System.Buffers.Binary;
using System.Text;
using DBreeze;
using DBreeze.Exceptions;
using DBreeze.LianaTrie;
using DBreeze.Storage;
using DBreeze.Storage.RemoteInstance;

internal static class RemoteParticipantTests
{
    private sealed class Link(RemoteTablesHandler server, string mode) : IRemoteInstanceCommunicator
    {
        internal int Probes, Checks, Strict, Opens, Roots, Markers;
        internal Action BeforeSecondOpen;
        private readonly HashSet<ulong> ids = new();

        public byte[] Send(byte[] packet)
        {
            int command = packet[1];
            if (command == 13)
            {
                if (packet.Length == 2)
                {
                    Probes++;
                    if (mode == "legacy") return [255];
                    if (mode == "lost") throw new IOException("Missing response");
                    if (mode == "invalid") return [1];
                }
                else if (++Checks == 2 && mode == "failed") return [255];
            }
            if (command == 14 && ++Strict == 2) BeforeSecondOpen?.Invoke();
            byte[] result = server.ParseProtocol(packet);
            if (command is 1 or 14)
            {
                string name = Encoding.UTF8.GetString(packet, 6, packet.Length - 6);
                if (ulong.TryParse(Path.GetFileName(name), out _))
                {
                    if (command == 1) Opens++;
                    if (result.Length == 33) ids.Add(BitConverter.ToUInt64(result, 1));
                }
            }
            else if (command is 4 or 6 && ids.Contains(BitConverter.ToUInt64(packet, 2)))
            {
                if (command == 4) Roots++;
                else Markers++;
            }
            return result;
        }
    }

    private static void Open(Link link)
    {
        using var db = new DBreezeRemoteEngine(new DBreezeConfiguration
        {
            DBreezeDataFolderName = "db", Storage = DBreezeConfiguration.eStorage.RemoteInstance,
            RICommunicator = link
        });
        using var tx = db.GetTransaction();
        if (tx.Select<int, int>("a", 1).Value != 7 || tx.Select<int, int>("b", 1).Value != 7)
            throw new Exception("Recovery returned an incomplete pair");
    }

    internal static void Run(string testRoot)
    {
        string root = Path.Combine(testRoot, "remote-recovery-" + Guid.NewGuid().ToString("N"));
        string folder = Path.Combine(root, "db");
        string first, second;
        using (var db = new DBreezeEngine(folder))
        {
            using var tx = db.GetTransaction();
            tx.SynchronizeTables("a", "b");
            tx.Insert("a", 1, 7);
            tx.Insert("b", 1, 7);
            tx.Commit();
            first = db.Scheme.GetTablePathFromTableName("a");
            second = db.Scheme.GetTablePathFromTableName("b");
        }

        string journal = Path.Combine(folder, "_DBreezeTranJrnl");
        using (var options = new DBreezeConfiguration { DBreezeDataFolderName = folder })
        using (var tree = new LTrie(new StorageLayer(journal, new TrieSettings(), options)))
        {
            byte[] key = new byte[8];
            key[7] = 1;
            byte[] names = Encoding.UTF8.GetBytes("<ArrayOfString><string>a</string><string>b</string></ArrayOfString>");
            tree.Add(ref key, ref names);
            tree.Commit();
        }
        byte[] decision = File.ReadAllBytes(journal);
        byte[] data = File.ReadAllBytes(second);
        byte[] marker = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(marker, long.MinValue + new FileInfo(first + ".rol").Length);
        File.WriteAllBytes(first + ".rhp", marker);
        File.Move(second, second + ".saved");

        using (var server = new RemoteTablesHandler(root))
        {
            foreach (string mode in new[] { "current", "lost", "invalid", "failed", "legacy" })
            {
                var link = new Link(server, mode);
                try
                {
                    Open(link);
                    throw new Exception("An incomplete recovery succeeded");
                }
                catch (DBreezeException) { }
                if (!File.ReadAllBytes(journal).SequenceEqual(decision) ||
                    !File.ReadAllBytes(first + ".rhp").SequenceEqual(marker) ||
                    link.Probes != 1 || link.Strict != 0 || link.Roots != 0 || link.Markers != 0)
                    throw new Exception("A failed remote check consumed the decision or a participant");
                if (mode == "legacy" ? link.Opens != 2 || new FileInfo(second).Length != 0 :
                    link.Opens != 0 || File.Exists(second))
                    throw new Exception("Unexpected creation during remote check");
            }

            foreach (int length in new[] { 0, 1, 63 })
            {
                File.WriteAllBytes(second, data[..length]);
                var link = new Link(server, "current");
                try
                {
                    Open(link);
                    throw new Exception("A short participant was accepted");
                }
                catch (DBreezeException ex) when (ex.GetBaseException() is InvalidDataException) { }
                if (link.Checks != 2 || link.Strict != 0 || link.Markers != 0 ||
                    !File.ReadAllBytes(second).SequenceEqual(data[..length]))
                    throw new Exception("A remote check changed a short file");
            }

            File.Move(second + ".saved", second, overwrite: true);
            var late = new Link(server, "current") { BeforeSecondOpen = () => File.Move(second, second + ".held") };
            try
            {
                Open(late);
                throw new Exception("Missing participant was recreated after the check");
            }
            catch (DBreezeException) { }
            if (late.Strict != 2 || late.Opens != 0 || File.Exists(second) ||
                !File.ReadAllBytes(journal).SequenceEqual(decision))
                throw new Exception("An existing-only open was retried as normal creation");
            File.Move(second + ".held", second);
            var final = new Link(server, "current");
            Open(final);
            if (final.Probes != 1 || final.Checks != 2 || final.Strict != 2)
                throw new Exception("Remote recovery skipped the final check");
            var normal = new Link(server, "current");
            Open(normal);
            if (normal.Probes + normal.Checks + normal.Strict != 0)
                throw new Exception("An empty journal sent recovery requests");
        }
        Directory.Delete(root, true);
    }
}
