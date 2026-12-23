using DBreeze;
using DBreeze.Storage;
using DBreeze.Storage.RemoteInstance;
using Mode = DBreeze.DBreezeConfiguration.eStorage;

internal static class StorageFileNameTests
{
    private sealed class Link(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public int Calls { get; private set; }

        public byte[] Send(byte[] packet)
        {
            Calls++;
            return handler.ParseProtocol(packet);
        }
    }

    internal static void Run(string testRoot)
    {
        string root = Path.Combine(testRoot, "storage-names-" + Guid.NewGuid().ToString("N"));
        foreach (var mode in new[] { Mode.MEMORY, Mode.DISK, Mode.RemoteInstance })
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, mode.ToString())).FullName;
            using var server = mode == Mode.RemoteInstance ? new RemoteTablesHandler(folder) : null;
            var link = server == null ? null : new Link(server);
            using var config = new DBreezeConfiguration { Storage = mode, RICommunicator = link };
            foreach (string name in new[] { "d1", "orders.2026.data", "10000101" })
            {
                string path = Path.Combine(folder, name);
                string target = mode == Mode.RemoteInstance ? name : path;
                Exercise(target, config);
                if (mode == Mode.MEMORY)
                {
                    if (Directory.EnumerateFileSystemEntries(folder).Any())
                        throw new Exception("A memory table created a file.");
                    continue;
                }

                Reopen(target, config);
                if (!File.Exists(path) || !File.Exists(path + ".rol") || !File.Exists(path + ".rhp"))
                    throw new Exception("The storage did not use the requested file name.");
            }

            config.Backup.BackupFolderName = Path.Combine(root, "backup-" + mode);
            if (mode != Mode.MEMORY)
            {
                int calls = link?.Calls ?? 0;
                foreach (string name in new[] { "d1", "unopened.data" })
                {
                    string path = Path.Combine(folder, name);
                    string target = mode == Mode.RemoteInstance ? name : path;
                    try
                    {
                        var storage = new StorageLayer(target, new TrieSettings(), config);
                        storage.Table_Dispose();
                        throw new Exception("Backup accepted a nonnumeric name.");
                    }
                    catch (FormatException) { }
                }
                if ((link?.Calls ?? 0) != calls || Directory.EnumerateFiles(folder, "unopened*").Any())
                    throw new Exception("Rejected backup name reached the store.");
                string numeric = mode == Mode.RemoteInstance ? "10000102" : Path.Combine(folder, "10000102");
                Exercise(numeric, config);
                Reopen(numeric, config);
            }
            else
            {
                Exercise(Path.Combine(folder, "volatile"), config);
                if (Directory.EnumerateFileSystemEntries(folder).Any())
                    throw new Exception("A memory table reached disk with backup enabled.");
            }
        }
    }

    private static void Exercise(string name, DBreezeConfiguration config)
    {
        var storage = new StorageLayer(name, new TrieSettings(), config);
        try
        {
            long start = storage.Length;
            storage.Table_WriteToTheEnd([1, 2, 3]);
            storage.Commit();
            storage.Table_WriteByOffset(start, [4, 5]);
            storage.Rollback();
            if (!storage.Table_Read(true, start, 3).SequenceEqual(new byte[] { 1, 2, 3 }))
                throw new Exception("Rollback lost committed bytes.");
        }
        finally { storage.Table_Dispose(); }
    }

    private static void Reopen(string name, DBreezeConfiguration config)
    {
        var storage = new StorageLayer(name, new TrieSettings(), config);
        try
        {
            if (!storage.Table_Read(true, storage.Length - 3, 3).SequenceEqual(new byte[] { 1, 2, 3 }))
                throw new Exception("Reopening lost committed bytes.");
        }
        finally { storage.Table_Dispose(); }
    }
}