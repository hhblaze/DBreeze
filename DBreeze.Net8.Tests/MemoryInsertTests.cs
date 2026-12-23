using System.Buffers.Binary;
using DBreeze;
using DBreeze.LianaTrie;
using DBreeze.Storage;

internal static class MemoryInsertTests
{
    private const int Page = 65536;

    private static long Address(byte[] pointer)
    {
        long offset = 0;
        foreach (byte b in pointer)
            offset = checked(offset * 256 + b);
        return offset;
    }

    private static void Equal(byte[] expected, byte[] actual)
    {
        if ((expected == null) != (actual == null) || !expected.AsSpan().SequenceEqual(actual))
            throw new Exception("Different data, including null versus empty.");
    }

    internal static void CrossPageWrites()
    {
        using var config = new DBreezeConfiguration { Storage = DBreezeConfiguration.eStorage.MEMORY };
        var storage = new StorageLayer("1", new TrieSettings(), config);
        try
        {
            var random = new Random(24);
            byte[] original = new byte[Page * 9 + 67];
            random.NextBytes(original.AsSpan(64));
            int position = 64;
            foreach (int end in new[] { 16384, 16385, Page - 1, Page + 1, 2 * Page, original.Length })
            {
                var chunk = original[position..end];
                if (Address(storage.Table_WriteToTheEnd(chunk)) != position)
                    throw new Exception("Append changed a logical address.");
                chunk.AsSpan().Clear();
                position = end;
            }
            Equal(original, storage.Table_Read(false, 0L, original.Length + 1));
            Equal(new byte[64], storage.Table_Read(true, 0L, original.Length));
            storage.Commit();
            for (int cycle = 0; cycle < 4; cycle++)
            {
                var draft = (byte[])original.Clone();
                void Change(int start, int count)
                {
                    byte[] data = new byte[count];
                    random.NextBytes(data);
                    storage.Table_WriteByOffset(start, data);
                    data.CopyTo(draft, start);
                }
                Change(Page - 7, Page * 6 + 30);
                // Force storage to save original bytes, then overlap a range
                // already written to the pages with a different value.
                for (int i = 0; i < 501; i++)
                    Change(Page * 2 - 3 + i, 11);
                Change(Page * 7 - 17, Page + 20);
                if (cycle >= 2)
                    storage.TransactionalCommit();

                Equal(draft, storage.Table_Read(false, 0L, draft.Length));
                Equal(original, storage.Table_Read(true, 0L, original.Length));
                Parallel.For(1, 10, i =>
                {
                    int start = i * Page - 33;
                    Equal(original[start..(start + 64)], storage.Table_Read(true, start, 64));
                });
                switch (cycle)
                {
                    case 0: storage.Rollback(); break;
                    case 1: storage.Commit(); original = draft; break;
                    case 2: storage.TransactionalRollback(); break;
                    default: storage.TransactionalCommitIsFinished(); original = draft; break;
                }
                Equal(original, storage.Table_Read(false, 0L, original.Length));
                Equal(original, storage.Table_Read(true, 0L, original.Length));
            }
            storage.RecreateFiles();
            if (storage.Length != 64 || Address(storage.Table_WriteToTheEnd([9])) != 64)
                throw new Exception("Recreation retained an earlier page.");
            Equal([9], storage.Table_Read(false, 64L, Page));
        }
        finally { storage.Table_Dispose(); }
    }

    internal static void RecordLayout()
    {
        using var config = new DBreezeConfiguration { Storage = DBreezeConfiguration.eStorage.MEMORY };
        foreach (int distance in new[] { 0, 1, 3, 5, 6, 7, 8, 10, 11, 12 })
        {
            var storage = new StorageLayer("1", new TrieSettings(), config);
            using var tree = new LTrie(storage);
            int start = Page - distance;
            storage.Table_WriteToTheEnd(new byte[start - 64]);
            byte[] key = [1, 2, 3, 4];
            byte[] value = new byte[Page * 2 + 19];
            new Random(distance).NextBytes(value);
            byte[] link = tree.Add(key, value);
            if (Address(link) != start)
                throw new Exception("Unexpected first record address.");
            tree.Commit();
            var expected = new byte[7 + key.Length + value.Length];
            BinaryPrimitives.WriteUInt16BigEndian(expected.AsSpan(1), (ushort)key.Length);
            BinaryPrimitives.WriteUInt32BigEndian(expected.AsSpan(3), (uint)value.Length);
            key.CopyTo(expected, 7);
            value.CopyTo(expected, 7 + key.Length);
            value.AsSpan().Clear();
            Equal(expected, storage.Table_Read(true, start, expected.Length));
        }
    }

    internal static void SplitAndReuse()
    {
        using var db = new DBreezeEngine(new DBreezeConfiguration { Storage = DBreezeConfiguration.eStorage.MEMORY });
        byte[][] keys = [[0, 0, 1], [0], [0, 0], [], [0, 0, 0], [255, 0], [255], [255, 255], [1, 2, 3], [1, 2, 0]];
        byte[][] values = [null, [], [31], [32], [33], [34], null, [], [35], [36]];
        var links = new byte[keys.Length][];
        using (var tx = db.GetTransaction())
        {
            for (int i = 0; i < keys.Length; i++)
            {
                tx.Insert("data", keys[i], values[i], out links[i], out bool updated);
                if (updated || links[i].Length != 8)
                    throw new Exception("A displaced leaf was counted twice.");
            }
            tx.Commit();
            for (int i = keys.Length - 1; i >= 0; i--)
            {
                tx.Insert("data", keys[i], new byte[] { 9 }, out var link, out bool existed, true);
                if (!existed)
                    throw new Exception("A prefix key disappeared.");
                Equal(links[i], link);
                Equal(values[i], tx.SelectDirect<byte[], byte[]>("data", links[i]).Value);
                if (values[i]?.Length > 0)
                    tx.InsertPart("data", keys[i], new byte[] { 88 }, 0);
            }
            tx.Rollback();
        }

        using var read = db.GetTransaction();
        if (read.Count("data") != (ulong)keys.Length)
            throw new Exception("Unexpected count after a split.");
        for (int i = 0; i < keys.Length; i++)
        {
            var row = read.Select<byte[], byte[]>("data", keys[i]);
            if (!row.Exists)
                throw new Exception("A committed key disappeared.");
            Equal(values[i], row.Value);
            Equal(values[i], read.SelectDirect<byte[], byte[]>("data", links[i]).Value);
        }
    }
}
