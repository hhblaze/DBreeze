using System.Buffers.Binary;
using DBreeze;
using DBreeze.DataTypes;
using DBreeze.LianaTrie;
using DBreeze.Storage;
using DBreeze.Storage.RemoteInstance;
using Mode = DBreeze.DBreezeConfiguration.eStorage;

internal static class NestedPointerWidthTests
{
    private const int RootSize = 64;
    private const int ChildWidth = 5;
    private static readonly byte[] Parent = [4];
    private static readonly byte[] First = [0x10, 1];
    private static readonly byte[] Second = [0x10, 2];
    private static readonly byte[] DeepParent = [0x20];
    private static readonly byte[] Single = [0x30];
    private static readonly byte[] Added = [0x31];
    private static readonly byte[] OriginalValue = [1, 2];
    private static readonly byte[] ShortUpdate = [3, 4];
    private static readonly byte[] LongerUpdate = Enumerable.Repeat((byte)0x45, 80).ToArray();
    private static ReadOnlySpan<byte> Signature => "dbreeze.tiesky.com"u8;

    private sealed class Loopback(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] request) => handler.ParseProtocol(request);
    }

    internal static void Run(string testRoot)
    {
        string folder = Directory.CreateDirectory(Path.Combine(testRoot, "nested-width-" + Guid.NewGuid().ToString("N"))).FullName;
        using var codecs = new DBreezeEngine(new DBreezeConfiguration { Storage = Mode.MEMORY, DBreezeDataFolderName = folder });
        foreach (var storage in Enum.GetValues<Mode>())
        {
            string path = Directory.CreateDirectory(Path.Combine(folder, storage.ToString())).FullName;
            bool remote = storage == Mode.RemoteInstance;
            if (remote)
                Directory.CreateDirectory(Path.Combine(path, "db"));
            using var server = remote ? new RemoteTablesHandler(path) : null;
            using var config = new DBreezeConfiguration
            {
                Storage = storage,
                DBreezeDataFolderName = remote ? "db" : path,
                RICommunicator = remote ? new Loopback(server) : null
            };

            for (ushort width = 1; width <= 8; width++)
            {
                string file = FileName(10000000 + width);
                try
                {
                    using (var tree = Open(file, config, width, out var store))
                    {
                        Seed(tree, width);
                        Verify(tree, store, width, updated: false, committed: true, direct: true);
                        Change(tree, width);
                        Verify(tree, store, width, updated: true, committed: false, direct: true);
                        tree.RollBack();
                        Verify(tree, store, width, updated: false, committed: true, direct: true);
                        Change(tree, width);
                        tree.Commit();
                        Verify(tree, store, width, updated: true, committed: true, direct: true);
                    }
                    if (storage == Mode.MEMORY)
                        continue;
                    using var reopened = Open(file, config, width, out var reopenedStore);
                    Verify(reopened, reopenedStore, width, updated: true, committed: true, direct: true);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"Nested pointer width {width} on {storage}.", ex);
                }
            }

            foreach (ushort width in new ushort[] { 4, 8 })
            {
                using var tree = Open(FileName(10000100 + width), config, width, out var store);
                RejectMixedRoot(tree, store, width);
            }

            string FileName(int number) => remote ? $"db/{number}" : Path.Combine(path, number.ToString());
        }
    }

    internal static void DiskExchange(string command, string folder, ushort width)
    {
        Directory.CreateDirectory(folder);
        using var codecs = new DBreezeEngine(new DBreezeConfiguration { Storage = Mode.MEMORY, DBreezeDataFolderName = folder });
        using var config = new DBreezeConfiguration { Storage = Mode.DISK, DBreezeDataFolderName = folder };
        using var tree = Open(Path.Combine(folder, "10000001"), config, width, out var store);
        switch (command)
        {
            case "seed":
                Seed(tree, width);
                Verify(tree, store, width, updated: false, committed: true, direct: false);
                break;
            case "change":
                Verify(tree, store, width, updated: false, committed: true, direct: false);
                Change(tree, width);
                tree.Commit();
                Verify(tree, store, width, updated: true, committed: true, direct: false);
                break;
            case "read-seed":
            case "read-changed":
                Verify(tree, store, width, updated: command == "read-changed", committed: true, direct: false);
                break;
            default:
                throw new ArgumentException(command);
        }
    }

    private static LTrie Open(string file, DBreezeConfiguration config, ushort width, out StorageLayer storage)
    {
        storage = new StorageLayer(file, new TrieSettings { POINTER_LENGTH = width }, config);
        return new LTrie(storage) { TableName = "nested-width" };
    }

    private static NestedTable Child(LTrie tree, uint slot, bool write, bool committed = false)
    {
        byte[] key = Parent;
        return tree.GetTable(tree.GetKey(key, committed, true), ref key, slot, tree, write, committed);
    }

    private static void Seed(LTrie tree, int width)
    {
        using (var child = Child(tree, 0, true))
        {
            child.Insert(First, OriginalValue);
            if (width > 1)
            {
                child.Insert(Second, new byte[] { 5 });
                using var deep = child.GetTable(DeepParent, 0);
                deep.Insert(Single, new byte[] { 6 });
            }
        }
        if (width > 1)
        {
            using var child = Child(tree, 2, true);
            child.Insert(Single, new byte[] { 7 });
        }
        tree.Commit();
    }

    private static void Change(LTrie tree, int width)
    {
        using var child = Child(tree, 0, true);
        child.Insert(First, width == 1 ? ShortUpdate : LongerUpdate);
        if (width == 1)
            return;

        using (var deep = child.GetTable(DeepParent, 0))
            deep.Insert(Added, new byte[] { 8 });
        using (var middle = Child(tree, 1, true))
            middle.Insert(Single, new byte[] { 9 });
        using (var right = Child(tree, 3, true))
            right.Insert(Single, new byte[] { 10 });
    }

    private static void Verify(LTrie tree, StorageLayer storage, int width, bool updated, bool committed, bool direct)
    {
        var parent = tree.GetKey(Parent, committed, true);
        Require(parent.Exists && parent.LinkToValue.Length == width, "Incorrect master row link width.");
        byte[] payload = parent.GetFullValue(committed);
        int slots = width == 1 ? 1 : updated ? 4 : 3;
        Require(payload?.Length == slots * RootSize, "Unexpected number of root slots.");
        using var child = Child(tree, 0, false, committed);
        byte[][] keys = width == 1 ? [First] : [First, Second, DeepParent];
        VerifyChildren(child, keys);
        VerifyRow(child, First, updated ? width == 1 ? ShortUpdate : LongerUpdate : OriginalValue, direct);
        if (committed)
            VerifyRoot(storage, payload.AsSpan(0, RootSize), child);
        if (width == 1)
            return;

        VerifyRow(child, Second, [5], direct);
        var deepParent = child.Select<byte[], byte[]>(DeepParent);
        using var deep = deepParent.GetTable(0);
        VerifyChildren(deep, updated ? [Single, Added] : [Single]);
        VerifyRow(deep, Single, [6], direct);
        if (updated)
            VerifyRow(deep, Added, [8], direct);
        if (committed)
            VerifyRoot(storage, deepParent.Value, deep);

        using var leftNeighbor = Child(tree, 1, false, committed);
        using var rightNeighbor = Child(tree, 2, false, committed);
        using var expanded = Child(tree, 3, false, committed);
        VerifyChildren(rightNeighbor, [Single]);
        VerifyRow(rightNeighbor, Single, [7], direct);
        if (committed)
            VerifyRoot(storage, payload.AsSpan(2 * RootSize, RootSize), rightNeighbor);
        if (!updated)
        {
            VerifyChildren(leftNeighbor, []);
            VerifyChildren(expanded, []);
            Require(payload.AsSpan(RootSize, RootSize).IndexOfAnyExcept((byte)0) < 0, "The unused middle slot changed.");
            return;
        }

        VerifyChildren(leftNeighbor, [Single]);
        VerifyRow(leftNeighbor, Single, [9], direct);
        VerifyChildren(expanded, [Single]);
        VerifyRow(expanded, Single, [10], direct);
        if (committed)
        {
            VerifyRoot(storage, payload.AsSpan(RootSize, RootSize), leftNeighbor);
            VerifyRoot(storage, payload.AsSpan(3 * RootSize, RootSize), expanded);
        }
    }

    private static void VerifyChildren(NestedTable table, byte[][] keys)
    {
        Require(table.Count() == (ulong)keys.Length, "Unexpected child count.");
        var expected = keys.Select(Convert.ToHexString).ToArray();
        Require(table.SelectForward<byte[], byte[]>().Select(row => Convert.ToHexString(row.Key)).SequenceEqual(expected), "Unexpected forward keys.");
        Require(table.SelectBackward<byte[], byte[]>().Select(row => Convert.ToHexString(row.Key)).SequenceEqual(expected.Reverse()), "Unexpected backward keys.");
    }

    private static void VerifyRow(NestedTable table, byte[] key, byte[] expected, bool direct)
    {
        var row = table.Select<byte[], byte[]>(key);
        Require(row.Exists && row.Value.AsSpan().SequenceEqual(expected), $"Missing child value for {Convert.ToHexString(key)}.");
        if (!direct)
            return;
        var byLink = table.SelectDirect<byte[], byte[]>(row.LinkToValue);
        Require(byLink.Exists && byLink.Key.AsSpan().SequenceEqual(key) && byLink.Value.AsSpan().SequenceEqual(expected),
            $"Incorrect direct child read for {Convert.ToHexString(key)}.");
    }

    private static void VerifyRoot(StorageLayer storage, ReadOnlySpan<byte> root, NestedTable child)
    {
        Require(root.Length == RootSize && root[0] == 1 && root[1] == 1, "Invalid child root framing.");
        Require(root.Slice(2 + ChildWidth + 8, Signature.Length).SequenceEqual(Signature), "The child signature moved from byte 15.");
        Require(BinaryPrimitives.ReadUInt64BigEndian(root.Slice(2 + ChildWidth, 8)) == child.Count(), "Incorrect eight-byte child count.");
        var addresses = new HashSet<long>();
        var visited = new HashSet<long>();
        Visit(Address(root.Slice(2, ChildWidth)));
        var actual = child.SelectForward<byte[], byte[]>().Select(row => Address(row.LinkToValue)).ToArray();
        Require(addresses.SetEquals(actual) && addresses.Count == actual.Length, "Child node links do not match the row addresses.");

        void Visit(long address)
        {
            Require(address >= RootSize && address <= storage.Length - 2 && visited.Add(address), "Invalid child node address.");
            byte[] header = storage.Table_Read(true, address, 2);
            int size = BinaryPrimitives.ReadUInt16BigEndian(header);
            const int ChildStride = ChildWidth + 2;
            Require(size >= ChildWidth && size <= ChildWidth + 256 * ChildStride && (size - ChildWidth) % ChildStride == 0,
                "Child node does not use five-byte pointer fields.");
            byte[] node = storage.Table_Read(true, address + 2, size);
            Require(node.Length == size, "Child node is truncated.");
            long terminal = Address(node.AsSpan(0, ChildWidth));
            if (terminal != 0)
                Require(addresses.Add(terminal), "Duplicate terminal record.");
            for (int i = ChildWidth; i < node.Length; i += ChildStride)
            {
                long target = Address(node.AsSpan(i + 2, ChildWidth));
                if (target == 0)
                    continue;
                byte kind = node[i + 1];
                Require(kind is 0 or 1, "Invalid child node branch tag.");
                if (kind == 0)
                    Visit(target);
                else
                    Require(addresses.Add(target), "Duplicate child record.");
            }
        }
    }

    private static void RejectMixedRoot(LTrie tree, StorageLayer storage, ushort width)
    {
        // This fixture contains only a legacy root header. Never open it with an old reader.
        byte[] root = new byte[RootSize];
        root[0] = root[1] = 1;
        Signature.CopyTo(root.AsSpan(10 + width));
        byte[] marker = [5];
        tree.Add(Parent, root);
        tree.Add(marker, [1]);
        tree.Commit();
        tree.Add(marker, [2]);
        Reject(write: false, committed: true);
        Reject(write: true, committed: false);
        byte[] key = Parent;
        var existing = tree.GetKey(key, false, true);
        storage.TrieSettings.POINTER_LENGTH = ChildWidth;
        try
        {
            ExpectRejection(() => tree.GetTable(existing, ref key, 0, tree, true, false));
        }
        finally
        {
            storage.TrieSettings.POINTER_LENGTH = width;
        }
        Require(tree.GetKey(marker, false, true).GetFullValue(false).AsSpan().SequenceEqual(new byte[] { 2 }), "Mixed root rejection discarded a valid draft edit.");
        tree.Commit();
        Require(tree.GetKey(marker, true, true).GetFullValue(true).AsSpan().SequenceEqual(new byte[] { 2 }), "Mixed root rejection prevented commit.");
        Require(tree.GetKey(Parent, true, true).GetFullValue(true).AsSpan().SequenceEqual(root), "Rejected root changed on disk.");

        void Reject(bool write, bool committed) => ExpectRejection(() => Child(tree, 0, write, committed));

        static void ExpectRejection(Func<NestedTable> open)
        {
            try { using var child = open(); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Accepted a mixed-width child root.");
        }
    }

    private static long Address(ReadOnlySpan<byte> data)
    {
        long result = 0;
        foreach (byte value in data)
            result = (result << 8) | value;
        return result;
    }

    private static void Require(bool expected, string message)
    {
        if (!expected)
            throw new InvalidOperationException(message);
    }
}
