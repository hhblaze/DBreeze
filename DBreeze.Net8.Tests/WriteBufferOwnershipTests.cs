using System.Buffers.Binary;
using DBreeze;
using DBreeze.LianaTrie;
using DBreeze.Storage;
using DBreeze.Storage.RemoteInstance;

internal static class WriteBufferOwnershipTests
{
    internal static void Run(string testRoot)
    {
        string root = Directory.CreateDirectory(Path.Combine(testRoot, "write-buffer-" + Guid.NewGuid().ToString("N"))).FullName;
        using var remote = new RemoteTablesHandler(Path.Combine(root, "remote"));
        foreach (var storage in new[] { DBreezeConfiguration.eStorage.MEMORY,
            DBreezeConfiguration.eStorage.DISK, DBreezeConfiguration.eStorage.RemoteInstance })
        {
            using var config = new DBreezeConfiguration
            {
                DBreezeDataFolderName = Directory.CreateDirectory(Path.Combine(root, storage.ToString())).FullName,
                Storage = storage
            };
            bool isRemote = storage == DBreezeConfiguration.eStorage.RemoteInstance;
            if (isRemote)
                config.RICommunicator = new Loopback(remote);
            string file = isRemote ? "10000001" : Path.Combine(config.DBreezeDataFolderName, "10000001");
            RawStorage(config, file);
            if (!isRemote)
            {
                DynamicBlocks(config);
                CustomStorage(config);
            }
        }
        BackupSnapshot(root);
    }

    private static void BackupSnapshot(string root)
    {
        string main = Directory.CreateDirectory(Path.Combine(root, "backup-source")).FullName;
        string archive = Directory.CreateDirectory(Path.Combine(root, "backup-stream")).FullName;
        string restored = Directory.CreateDirectory(Path.Combine(root, "backup-restored")).FullName;
        const string number = "10000001";
        string file = Path.Combine(main, number);
        using (var config = new DBreezeConfiguration { DBreezeDataFolderName = main })
        {
            config.Backup.BackupFolderName = archive;
            RawStorage(config, file);
        }

        new BackupRestorer { BackupFolder = archive, DataBaseFolder = restored }.StartRestoration();
        Equal(File.ReadAllBytes(file), File.ReadAllBytes(Path.Combine(restored, number)),
            "Backup replay changed bytes from the snapshot pages.");
    }

    private static void RawStorage(DBreezeConfiguration config, string file)
    {
        var storage = new StorageLayer(file, new TrieSettings(), config);
        long address;
        byte[] expected = { 7, 42, 9, 4, 17, 18, 19, 8 };
        try
        {
            byte[] initial = { 1, 2, 3, 4, 5, 6, 7, 8 };
            address = Decode(storage.Table_WriteToTheEnd(initial));
            Array.Fill(initial, (byte)99);
            Equal([1, 2, 3, 4, 5, 6, 7, 8], storage.Table_Read(false, address, 8),
                "Append retained the input array.");
            storage.Commit();

            byte[] reusable = { 7, 8, 9 };
            storage.Table_WriteByOffset(address, reusable);
            byte[] encodedOffset = new byte[8];
            BinaryPrimitives.WriteInt64BigEndian(encodedOffset, address + 1);
            byte[] middle = { 42 };
            storage.Table_WriteByOffset(encodedOffset, middle);
            middle[0] = 77;
            reusable[0] = 17;
            reusable[1] = 18;
            reusable[2] = 19;
            BinaryPrimitives.WriteInt64BigEndian(encodedOffset, address + 4);
            storage.Table_WriteByOffset(encodedOffset, reusable);
            Array.Fill(reusable, (byte)99);
            Array.Fill(encodedOffset, (byte)99);

            Equal(expected, storage.Table_Read(false, address, 8),
                "Overlapping or repeated overwrite retained an input array.");
            Equal([1, 2, 3, 4, 5, 6, 7, 8], storage.Table_Read(true, address, 8),
                "An overwrite changed the published bytes before commit.");
            storage.TransactionalCommit();
            storage.TransactionalCommitIsFinished();
            Equal(expected, storage.Table_Read(true, address, 8), "Commit published mutated input.");

            byte[] patch = { 51, 52 };
            storage.Table_WriteByOffset(address + 2, patch);
            Array.Fill(patch, (byte)99);
            Equal([51, 52], storage.Table_Read(false, address + 2, 2), "Draft was mutated.");
            storage.Rollback();
            Equal(expected, storage.Table_Read(false, address, 8), "Rollback lost the committed bytes.");

            long appended = Decode(storage.Table_WriteToTheEnd([31, 32, 33]));
            byte[] tail = { 54 };
            storage.Table_WriteByOffset(appended + 1, tail);
            tail[0] = 99;
            Equal([31, 54, 33], storage.Table_Read(false, appended, 3), "The sequential write borrowed its array.");
            storage.Commit();
            Equal([31, 54, 33], storage.Table_Read(true, appended, 3), "The sequential write did not persist.");
            LargeSnapshots(storage);
        }
        finally
        {
            storage.Table_Dispose();
        }

        if (config.Storage == DBreezeConfiguration.eStorage.MEMORY)
            return;
        var reopened = new StorageLayer(file, new TrieSettings(), config);
        try
        {
            Equal(expected, reopened.Table_Read(true, address, 8), "Reopening changed the overwritten bytes.");
            Equal([31, 54, 33], reopened.Table_Read(true, address + 8, 3), "Reopening changed the appended bytes.");
        }
        finally
        {
            reopened.Table_Dispose();
        }
    }

    private static void LargeSnapshots(StorageLayer storage)
    {
        const int block = 4096;
        const int count = 65;
        byte[] expected = new byte[block * count];
        long offset = Decode(storage.Table_WriteToTheEnd(expected));
        storage.Commit();

        byte[] blockBuffer = new byte[block];
        for (int i = 0; i < count; i++)
        {
            Array.Fill(blockBuffer, (byte)(i + 1));
            storage.Table_WriteByOffset(offset + i * block, blockBuffer);
            blockBuffer.CopyTo(expected, i * block);
        }
        Array.Clear(blockBuffer);

        const int pageBoundary = 16 * block;
        byte[] overlap = { 91, 92, 93, 94, 95 };
        storage.Table_WriteByOffset(offset + pageBoundary - 2, overlap);
        overlap.CopyTo(expected, pageBoundary - 2);
        Array.Clear(overlap);
        Equal(expected, storage.Table_Read(false, offset, expected.Length),
            "An overlap across snapshot pages lost data.");
        storage.Commit();

        // Larger inputs use an independent buffer and can overlap a pooled write.
        byte[] large = new byte[2 * pageBoundary];
        Array.Fill(large, (byte)121);
        storage.Table_WriteByOffset(offset, large);
        Array.Clear(large);
        storage.Table_WriteByOffset(offset + pageBoundary - 1, [81, 82, 83]);
        Equal([121, 81, 82, 83, 121], storage.Table_Read(false, offset + pageBoundary - 2, 5),
            "The large snapshot changed before rollback.");
        storage.Rollback();
        Equal(expected, storage.Table_Read(true, offset, expected.Length),
            "Reusing snapshot pages changed previously committed data.");
    }

    private static void DynamicBlocks(DBreezeConfiguration config)
    {
        using var engineConfig = new DBreezeConfiguration
        {
            Storage = config.Storage,
            DBreezeDataFolderName = Directory.CreateDirectory(Path.Combine(config.DBreezeDataFolderName, "blocks")).FullName
        };
        using var engine = new DBreezeEngine(engineConfig);
        byte[] pointer, fixedPointer;
        using (var tx = engine.GetTransaction())
        {
            pointer = tx.InsertDataBlock("data", null, [1, 2, 3]);
            fixedPointer = tx.InsertDataBlockWithFixedAddress("data", null, new byte[] { 4, 5, 6 });
            tx.Insert("data", 1, new byte[] { 10, 11, 12 });
            using var child = tx.InsertTable("data", 2, 0);
            child.Insert(1, new byte[] { 13, 14, 15 });
            tx.Commit();
        }
        using (var tx = engine.GetTransaction())
        {
            byte[] buffer = { 7, 8, 9 };
            pointer = tx.InsertDataBlock("data", pointer, buffer);
            buffer[0] = 17;
            fixedPointer = tx.InsertDataBlockWithFixedAddress("data", fixedPointer, buffer);
            buffer[0] = 27;
            tx.Insert("data", 1, buffer);
            buffer[0] = 37;
            tx.InsertPart("data", 1, buffer, 1);
            buffer[0] = 47;
            using var child = tx.InsertTable("data", 2, 0);
            child.Insert(1, buffer);
            Array.Fill(buffer, (byte)99);
            tx.Commit();
        }
        using var read = engine.GetTransaction();
        Equal([7, 8, 9], read.SelectDataBlock("data", pointer), "A dynamic block retained the input.");
        Equal([17, 8, 9], read.SelectDataBlockWithFixedAddress<byte[]>("data", fixedPointer),
            "A fixed-address block retained the input.");
        Equal([27, 37, 8, 9], read.Select<int, byte[]>("data", 1).Value,
            "An ordinary update mixed input values.");
        using var selected = read.SelectTable<int>("data", 2, 0);
        Equal([47, 8, 9], selected.Select<int, byte[]>(1).Value, "A nested update retained the input.");
    }

    private static void CustomStorage(DBreezeConfiguration config)
    {
        var storage = new TrackingStorage(config);
        using var tree = new LTrie(storage);
        byte[] key = { 1 };
        tree.Add(key, [11]);
        tree.Commit();
        tree.Add(key, [12]);
        tree.Commit();
        if (storage.LongOffsetWrites == 0 || storage.EncodedOffsetWrites == 0)
            throw new Exception("The trie bypassed a custom IStorage overload.");
        Equal([12], tree.GetKey(key, true, false).GetFullValue(true), "Custom storage lost the update.");
    }

    private sealed class TrackingStorage(DBreezeConfiguration config)
        : StorageLayer(Path.Combine(config.DBreezeDataFolderName, "10000007"), new TrieSettings(), config), IStorage
    {
        internal int LongOffsetWrites, EncodedOffsetWrites;

        void IStorage.Table_WriteByOffset(long offset, byte[] data)
        {
            LongOffsetWrites++;
            base.Table_WriteByOffset(offset, data);
        }

        void IStorage.Table_WriteByOffset(byte[] offset, byte[] data)
        {
            EncodedOffsetWrites++;
            base.Table_WriteByOffset(offset, data);
        }
    }

    private sealed class Loopback(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] packet) => handler.ParseProtocol(packet);
    }

    private static long Decode(byte[] storagePointer)
    {
        long offset = 0;
        foreach (byte value in storagePointer)
            offset = (offset << 8) | value;
        return offset;
    }

    private static void Equal(byte[] expected, byte[] actual, string message)
    {
        if (actual == null || !expected.AsSpan().SequenceEqual(actual))
            throw new Exception(message);
    }
}
