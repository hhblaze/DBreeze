using DBreeze;
using DBreeze.Storage;
using DBreeze.Storage.RemoteInstance;

internal static class StoragePhaseTests
{
    private enum Completion { Rollback, TransactionalRollback, Commit, Finish, Recreate }

    internal static void Run(string testRoot)
    {
        string root = Directory.CreateDirectory(Path.Combine(testRoot, "storage-phase-" + Guid.NewGuid().ToString("N"))).FullName;
        string serverPath = Path.Combine(root, "remote");
        using var remote = new RemoteTablesHandler(serverPath);
        foreach (var mode in new[] { DBreezeConfiguration.eStorage.MEMORY,
            DBreezeConfiguration.eStorage.DISK, DBreezeConfiguration.eStorage.RemoteInstance })
        {
            string path = Directory.CreateDirectory(Path.Combine(root, mode.ToString())).FullName;
            using var config = new DBreezeConfiguration { DBreezeDataFolderName = path, Storage = mode };
            bool isRemote = mode == DBreezeConfiguration.eStorage.RemoteInstance;
            if (isRemote)
                config.RICommunicator = new Loopback(remote);

            foreach (Completion completion in Enum.GetValues<Completion>())
                foreach (bool overwrite in new[] { false, true })
                {
                    string number = (10000001 + 2 * (int)completion + (overwrite ? 1 : 0)).ToString();
                    string file = isRemote ? number : Path.Combine(path, number);
                    Exercise(config, file, isRemote ? Path.Combine(serverPath, number) : file, completion, overwrite);
                }
        }
    }

    private static void Exercise(DBreezeConfiguration config, string name, string physicalFile, Completion completion, bool overwrite)
    {
        var storage = new StorageLayer(name, new TrieSettings(), config);
        long nextAddress, physicalLength;
        try
        {
            long rootLength = storage.Length;
            byte[] original = { 11, 12, 13 };
            long seed = Decode(storage.Table_WriteToTheEnd(original));
            storage.Commit();
            long committedLength = storage.Length;
            Check(seed == rootLength && committedLength == seed + original.Length, "Seed length.");

            if (overwrite)
                storage.Table_WriteByOffset(seed, [71]);
            long added = Decode(storage.Table_WriteToTheEnd([21, 22, 23]));
            Check(added == committedLength, "The prepared append started at an unexpected address.");
            Equal([], storage.Table_Read(true, added + 1, 2), "Unprepared append appeared in the confirmed view.");
            storage.TransactionalCommit();
            Check(storage.Length == committedLength, "Prepare published the new length.");
            Equal(original, storage.Table_Read(true, seed, original.Length), "Prepare exposed an overwrite.");
            Equal([], storage.Table_Read(true, added, 3), "Prepare changed the exact EOF boundary.");
            Equal([22, 23], storage.Table_Read(true, added + 1, 2), "Prepare lost the direct address continuation.");

            long expectedLength;
            switch (completion)
            {
                case Completion.Rollback:
                case Completion.TransactionalRollback:
                    if (completion == Completion.Rollback)
                        storage.Rollback();
                    else
                        storage.TransactionalRollback();
                    Equal(original, storage.Table_Read(true, seed, original.Length), "Rollback lost the old bytes.");
                    Equal([], storage.Table_Read(true, added + 1, 2), "Rollback left the prepared view active.");
                    Equal([21, 22, 23], storage.Table_Read(false, added, 3), "Rollback truncated the raw append.");
                    expectedLength = committedLength;
                    break;
                case Completion.Commit:
                case Completion.Finish:
                    if (completion == Completion.Commit)
                        storage.Commit();
                    else
                        storage.TransactionalCommitIsFinished();
                    Equal([(byte)(overwrite ? 71 : 11), 12, 13, 21, 22, 23], storage.Table_Read(true, seed, 6), "Commit lost data.");
                    expectedLength = added + 3;
                    break;
                default:
                    storage.RecreateFiles();
                    expectedLength = rootLength;
                    break;
            }
            Check(storage.Length == expectedLength, "The completed storage phase published a wrong length.");

            // Force a physical write on DISK and RemoteInstance. No prepare was
            // called for this cycle. An address above the published length must
            // use the ordinary read boundary again.
            long paddingAddress = Decode(storage.Table_WriteToTheEnd([41]));
            long expectedTail = completion == Completion.Recreate ? rootLength : added + 3;
            Check(paddingAddress == expectedTail, "Completion reused an existing append address.");
            byte[] payload = new byte[1_048_577];
            payload[0] = 51;
            payload[^1] = 52;
            nextAddress = Decode(storage.Table_WriteToTheEnd(payload));
            physicalLength = nextAddress + payload.Length;
            Check(nextAddress == paddingAddress + 1 && storage.Length == expectedLength, "A new append published its length.");
            Equal([], storage.Table_Read(true, nextAddress, 2), "A new cycle still used the prepared read boundary.");
            Equal([51, 0], storage.Table_Read(false, nextAddress, 2), "Writer lost the pending payload.");

            storage.Rollback();
            Check(storage.Length == expectedLength, "Unprepared rollback changed the confirmed length.");
            Equal([51, 0], storage.Table_Read(false, nextAddress, 2), "Unprepared rollback truncated the physical tail.");
            Equal([], storage.Table_Read(true, nextAddress, 2), "Unprepared rollback exposed the tail.");
            storage.Commit();
            Check(storage.Length == physicalLength, "A raw commit did not publish the retained physical length.");
        }
        finally
        {
            storage.Table_Dispose();
        }

        if (config.Storage == DBreezeConfiguration.eStorage.MEMORY)
            return;

        Check(new FileInfo(physicalFile).Length == physicalLength, "The physical file length changed at close.");
        var reopened = new StorageLayer(name, new TrieSettings(), config);
        try
        {
            Check(reopened.Length == physicalLength, "Reopen did not retain the previous addresses.");
            Equal([51, 0], reopened.Table_Read(true, nextAddress, 2), "Reopen lost the retained append.");
            Equal([52], reopened.Table_Read(true, physicalLength - 1, 1), "Reopen lost the last byte.");
        }
        finally
        {
            reopened.Table_Dispose();
        }
    }

    private sealed class Loopback(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] packet) => handler.ParseProtocol(packet);
    }

    private static long Decode(byte[] pointer)
    {
        long offset = 0;
        foreach (byte value in pointer)
            offset = (offset << 8) | value;
        return offset;
    }

    private static void Equal(byte[] expected, byte[] actual, string message) =>
        Check(actual != null && expected.AsSpan().SequenceEqual(actual), message);

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }
}
