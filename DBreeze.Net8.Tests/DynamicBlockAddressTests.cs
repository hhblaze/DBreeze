using System.Buffers.Binary;
using System.Reflection;
using DBreeze;
using DBreeze.DataTypes;
using DBreeze.LianaTrie;
using DBreeze.Storage;
using DBreeze.Storage.RemoteInstance;
using DBreeze.Transactions;
using DBreeze.Utils;
using Mode = DBreeze.DBreezeConfiguration.eStorage;

internal static class DynamicBlockAddressTests
{
    private enum Kind { Ordinary, Nested, Fixed }

    private const int Working = 100;
    private static readonly byte[] Empty = Array.Empty<byte>();
    private static readonly byte[] Initial = [1, 2, 3, 4, 5, 6];
    private static readonly byte[] Shorter = [81, 82, 83];
    private static readonly byte[] Grown = [11, 12, 13, 14, 15, 16, 17, 18, 19];
    private static readonly byte[] Final = [27, 28, 29];
    private static readonly byte[][] Payloads = [null, Empty, Initial];
    private const BindingFlags InstanceFields = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    private sealed class Loopback(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] request) => handler.ParseProtocol(request);
    }

    internal static void Run(string testRoot)
    {
        EmptyPointerContract();
        foreach (var storage in Enum.GetValues<Mode>())
        {
            string path = Directory.CreateDirectory(Path.Combine(testRoot, $"block-address-{storage}-{Guid.NewGuid():N}")).FullName;
            bool remote = storage == Mode.RemoteInstance;
            string serverPath = Path.Combine(path, "server");
            if (remote)
                Directory.CreateDirectory(Path.Combine(serverPath, "raw"));
            using var server = remote ? new RemoteTablesHandler(serverPath) : null;
            using (var config = CreateConfig())
            using (DBreezeEngine engine = Open(config))
            {
                foreach (var kind in Enum.GetValues<Kind>())
                {
                    try
                    {
                        Exercise(engine, kind);
                        VerifyCommitted(engine, kind);
                    }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException($"{storage} / {kind} block.", ex);
                    }
                }
                for (ushort width = 1; width <= 8; width++)
                {
                    int number = 10000000 + width;
                    string file = remote ? $"raw/{number}" : Path.Combine(path, number.ToString());
                    try { Raw(config, file, width); }
                    catch (Exception ex) { throw new InvalidOperationException($"{storage} / direct width {width}.", ex); }
                }
            }
            if (storage == Mode.MEMORY)
                continue;
            using var reopenConfig = CreateConfig();
            using DBreezeEngine reopened = Open(reopenConfig);
            foreach (var kind in Enum.GetValues<Kind>())
                VerifyCommitted(reopened, kind);

            DBreezeConfiguration CreateConfig() => new()
            {
                Storage = storage,
                DBreezeDataFolderName = remote ? "db" : Path.Combine(path, "db"),
                RICommunicator = remote ? new Loopback(server) : null
            };

            DBreezeEngine Open(DBreezeConfiguration config) => remote ? new DBreezeRemoteEngine(config) : new DBreezeEngine(config);
        }
    }

    private static void Exercise(DBreezeEngine engine, Kind kind)
    {
        using (var tx = Begin(engine))
        using (var blocks = new BlockTable(tx, kind, write: true))
        {
            byte[] issuedNull = blocks.WriteRaw(null, null);
            Require(issuedNull.Length == 16 && Address(issuedNull) == 0 && Capacity(issuedNull) == 0 &&
                BinaryPrimitives.ReadUInt32BigEndian(issuedNull.AsSpan(12)) == 0x80000000,
                "Unexpected encoding of a new null block.");
            byte[][] emptyPointers = [null, Empty, new byte[16], issuedNull];
            for (int form = 0; form < emptyPointers.Length; form++)
            {
                byte[] initial = emptyPointers[form];
                CheckValue(blocks.ReadRaw(initial), null, $"Absent block form {form}");
                for (int value = 0; value < Payloads.Length; value++)
                {
                    byte[] pointer = blocks.Write(initial, Payloads[value]);
                    if (kind == Kind.Fixed)
                        Require(!ReferenceEquals(pointer, initial) && Address(pointer) >= 64,
                            "A fixed allocation returned its empty argument.");
                    blocks.Store(form * Payloads.Length + value, pointer);
                    CheckDescriptor(blocks.Descriptor(pointer), Payloads[value], Payloads[value]?.Length ?? 0);
                }
            }
            blocks.Store(Working, blocks.Write(null, Initial));
            tx.Commit();
        }

        using (var tx = Begin(engine))
        using (var blocks = new BlockTable(tx, kind, write: true))
        {
            byte[] reference = blocks.Reference(Working);
            ulong original = Address(blocks.Descriptor(reference));
            Change(blocks, kind, Shorter, Initial.Length, original);
            tx.Commit();

            Change(blocks, kind, [41, 42], Initial.Length, original);
            Change(blocks, kind, null, Initial.Length, original);
            Change(blocks, kind, Empty, Initial.Length, original);
            tx.Rollback();
        }

        using (var tx = Begin(engine))
        {
            tx.SynchronizeTables("block-address-" + kind, "block-markers");
            using var blocks = new BlockTable(tx, kind, write: true);
            byte[] prior = blocks.Reference(Working);
            byte[] descriptor = blocks.Descriptor(prior);
            CheckValue(blocks.Read(prior), Shorter, "Rollback restored the shorter payload");
            ulong oldAddress = Address(descriptor);
            byte[] grown = Change(blocks, kind, Grown, Grown.Length);
            Require(Address(blocks.Descriptor(grown)) != oldAddress, "Growth reused an undersized reservation.");

            byte[] preserved = blocks.Descriptor(grown);
            blocks.ForbidOverwrite();
            byte[] last = Change(blocks, kind, Final, Final.Length);
            Require(Address(blocks.Descriptor(last)) != Address(preserved), "The data block ignored overwrite prohibition.");
            CheckValue(blocks.ReadRaw(preserved), Grown, "Previous payload under overwrite prohibition");
            tx.Insert("block-markers", (int)kind, 72);

            foreach (int length in new[] { 1, 15, 17, 24 })
            {
                byte[] wrongSize = new byte[length];
                wrongSize[^1] = 1;
                Reject(() => blocks.Write(wrongSize, Shorter), $"Wrong descriptor length {length}");
                CheckValue(blocks.Read(wrongSize), null, $"Read with descriptor length {length}");
                Reject(() => tx.InsertDataBlock("never-block", wrongSize, Initial), "Wrong length on unopened table");
                Reject(() => tx.InsertDataBlockWithFixedAddress("never-fixed", wrongSize, Initial), "Wrong fixed length on unopened table");
            }
            Require(!engine.Scheme.IfUserTableExists("never-block") && !engine.Scheme.IfUserTableExists("never-fixed"),
                "A descriptor-size error registered a table.");
            if (kind == Kind.Fixed)
                Reject(() => blocks.Write(preserved, Initial), "Fixed link pointing to a non-descriptor payload");
            CheckValue(blocks.Read(last), Final, "Valid draft remained after rejection");
            Require(tx.Select<int, int>("block-markers", (int)kind).Value == 72, "Rejection lost an independent draft edit.");
            tx.Commit();
        }
    }

    private static byte[] Change(BlockTable blocks, Kind kind, byte[] value, int capacity, ulong? offset = null)
    {
        byte[] previous = blocks.Reference(Working);
        byte[] result = blocks.Write(previous, value);
        if (kind == Kind.Fixed)
            Require(ReferenceEquals(previous, result), "An existing fixed update did not return the same external array.");
        else
            blocks.Store(Working, result);
        byte[] descriptor = blocks.Descriptor(result);
        CheckDescriptor(descriptor, value, capacity);
        if (offset.HasValue)
            Require(Address(descriptor) == offset, "An update within the reservation moved the block.");
        CheckValue(blocks.Read(result), value, "Updated content");
        return result;
    }

    private static void VerifyCommitted(DBreezeEngine engine, Kind kind)
    {
        using var tx = Begin(engine);
        using var blocks = new BlockTable(tx, kind, write: false);
        for (int form = 0; form < 4; form++)
        for (int value = 0; value < Payloads.Length; value++)
        {
            int key = form * Payloads.Length + value;
            var row = blocks.Row(key);
            Require(row.Exists, "A stored block reference disappeared.");
            CheckDescriptor(blocks.Descriptor(row.Value), Payloads[value], Payloads[value]?.Length ?? 0);
            CheckValue(blocks.Read(row.Value), Payloads[value], $"Committed block {key}");
            CheckValue(blocks.ReadRow(row), Payloads[value], $"Read through row {key}");
        }

        var working = blocks.Row(Working);
        Require(working.Exists, "The committed working block disappeared.");
        CheckDescriptor(blocks.Descriptor(working.Value), Final, Final.Length);
        CheckValue(blocks.Read(working.Value), Final, "Committed working block");
        CheckValue(blocks.ReadRow(working), Final, "Committed working block through row");
        Require(tx.Select<int, int>("block-markers", (int)kind).Value == 72, "The independent edit was not committed.");
    }

    private static void Raw(DBreezeConfiguration config, string file, ushort width)
    {
        byte[] valid;
        using (var tree = new LTrie(new StorageLayer(file, new TrieSettings { POINTER_LENGTH = width }, config)))
        {
            valid = WriteRaw(tree, null, Initial);
            tree.Commit();
            ulong address = Address(valid);
            Require(address >= 64 && (width == 8 || address >> (width * 8) == 0), "Block exceeds the direct tree width.");
            CheckDescriptor(valid, Initial, Initial.Length);
            byte[] reduced = WriteRaw(tree, valid, Shorter);
            Require(Address(reduced) == address, "Direct shortening moved the reservation.");
            CheckDescriptor(reduced, Shorter, Initial.Length);
            Reject(() => WriteRaw(tree, new byte[15], Initial), "Direct wrong descriptor size");
            CheckStructuralValidation(tree, valid, width);
            CheckValue(ReadRaw(tree, reduced, false), Shorter, "Direct draft remained after failed writes");
            tree.RollBack();
            CheckValue(ReadRaw(tree, valid, true), Initial, "Direct rollback restored payload");

            byte[] key = [1];
            using var child = tree.GetTable(tree.GetKey(key, false, true), ref key, 0, tree, true, false);
            byte[] nested = child.InsertDataBlock(null, Shorter);
            child.Insert(1, nested);
            object holder = typeof(NestedTable).GetField("_tbl", InstanceFields).GetValue(child);
            var childTree = (LTrie)holder.GetType().GetField("table", InstanceFields).GetValue(holder);
            CheckStructuralValidation(childTree, nested, Math.Min((int)width, 5));
            tree.Commit();
            CheckValue(child.SelectDataBlock(nested), Shorter, "Direct nested block");
        }
        if (config.Storage == Mode.MEMORY)
            return;
        using var reopened = new LTrie(new StorageLayer(file, new TrieSettings { POINTER_LENGTH = width }, config));
        CheckValue(ReadRaw(reopened, valid, true), Initial, "Reopened direct block");
        byte[] parent = [1];
        using var reader = reopened.GetTable(reopened.GetKey(parent, true, true), ref parent, 0, reopened, false, true);
        CheckValue(reader.Select<int, byte[]>(1).GetDataBlock(), Shorter, "Reopened direct nested block");
    }

    private static void EmptyPointerContract()
    {
        foreach (ushort width in new ushort[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 16 })
        {
            byte[] missing = null;
            Require(missing._IfPointerIsEmpty(width), $"Null pointer at width {width}.");
            if (width != 0)
                Require(new byte[width - 1]._IfPointerIsEmpty(width), $"Short pointer at width {width}.");
            Require(new byte[width]._IfPointerIsEmpty(width), $"Exact zero pointer at width {width}.");
            byte[] padded = new byte[width + 1];
            bool prefix = width is >= 1 and <= 8;
            Require(padded._IfPointerIsEmpty(width) == prefix, $"Zero suffix at width {width}.");
            padded[^1] = 9;
            Require(padded._IfPointerIsEmpty(width) == prefix, $"Nonzero suffix at width {width}.");
            for (int position = 0; position < width; position++)
            {
                byte[] set = new byte[width];
                set[position] = 1;
                Require(!set._IfPointerIsEmpty(width), $"Nonzero prefix byte {position} at width {width}.");
            }
        }
    }

    private sealed class BlockTable : IDisposable
    {
        private readonly Transaction _tx;
        private readonly NestedTable _child;
        private readonly string _name;
        private readonly bool _fixed;

        public BlockTable(Transaction tx, Kind kind, bool write)
        {
            _tx = tx;
            _name = "block-address-" + kind;
            _fixed = kind == Kind.Fixed;
            if (kind == Kind.Nested)
                _child = write ? tx.InsertTable(_name, 11, 0) : tx.SelectTable(_name, 11, 0);
        }

        public Row<int, byte[]> Row(int key) => _child == null ? _tx.Select<int, byte[]>(_name, key) : _child.Select<int, byte[]>(key);
        public byte[] Reference(int key) => Row(key).Value;
        public byte[] Descriptor(byte[] pointer) => _fixed ? ReadRaw(pointer) : pointer;
        public byte[] ReadRow(Row<int, byte[]> row) => _fixed ? row.GetDataBlockWithFixedAddress<byte[]>() : row.GetDataBlock();
        public byte[] Read(byte[] pointer) => _fixed ? _tx.SelectDataBlockWithFixedAddress<byte[]>(_name, pointer) : ReadRaw(pointer);
        public byte[] ReadRaw(byte[] pointer) => _child == null ? _tx.SelectDataBlock(_name, pointer) : _child.SelectDataBlock(pointer);
        public byte[] Write(byte[] pointer, byte[] data) => _fixed ? _tx.InsertDataBlockWithFixedAddress(_name, pointer, data) : WriteRaw(pointer, data);
        public byte[] WriteRaw(byte[] pointer, byte[] data) => _child == null ? _tx.InsertDataBlock(_name, pointer, data) : _child.InsertDataBlock(pointer, data);

        public void Store(int key, byte[] pointer)
        {
            if (_child == null)
                _tx.Insert(_name, key, pointer);
            else
                _child.Insert(key, pointer);
        }

        public void ForbidOverwrite()
        {
            if (_child == null)
                _tx.Technical_SetTable_OverwriteIsNotAllowed(_name);
            else
                _child.Technical_SetTable_OverwriteIsNotAllowed();
        }

        public void Dispose() => _child?.Dispose();
    }

    private static Transaction Begin(DBreezeEngine engine) =>
        engine is DBreezeRemoteEngine remote ? remote.GetTransaction() : engine.GetTransaction();

    private static byte[] WriteRaw(LTrie tree, byte[] pointer, byte[] data) => tree.InsertDataBlock(ref pointer, ref data);
    private static byte[] ReadRaw(LTrie tree, byte[] pointer, bool committed) => tree.SelectDataBlock(ref pointer, committed);
    private static ulong Address(byte[] pointer) => BinaryPrimitives.ReadUInt64BigEndian(pointer);
    private static uint Capacity(byte[] pointer) => BinaryPrimitives.ReadUInt32BigEndian(pointer.AsSpan(8, 4));

    private static void CheckStructuralValidation(LTrie tree, byte[] valid, int width)
    {
        // Validate the descriptor itself without passing invalid addresses to a storage operation.
        object cache = typeof(LTrie).GetField("Cache", InstanceFields).GetValue(tree);
        MethodInfo check = cache.GetType().GetMethod("TryGetBlockLength", InstanceFields);
        Require((bool)check.Invoke(cache, [valid, 0]), "A generated descriptor failed validation.");

        var outsideWidth = new byte[16];
        BinaryPrimitives.WriteUInt64BigEndian(outsideWidth, width == 8 ? ulong.MaxValue : 1UL << (width * 8));
        CheckRejected(outsideWidth);

        var inconsistentLength = valid.ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(inconsistentLength.AsSpan(12), Capacity(valid) + 1);
        CheckRejected(inconsistentLength);

        void CheckRejected(byte[] descriptor)
        {
            try { check.Invoke(cache, [descriptor, 0]); }
            catch (TargetInvocationException error) when (error.InnerException is ArgumentException) { return; }
            throw new InvalidOperationException("The block descriptor must fail structural validation.");
        }
    }

    private static void CheckDescriptor(byte[] pointer, byte[] payload, int capacity)
    {
        Require(pointer?.Length == 16, "Descriptor must have 16 bytes.");
        Require(Capacity(pointer) == capacity, "Unexpected block capacity.");
        uint length = BinaryPrimitives.ReadUInt32BigEndian(pointer.AsSpan(12, 4));
        Require(length == (payload == null ? 0x80000000u : (uint)payload.Length), "Unexpected logical length.");
    }

    private static void CheckValue(byte[] actual, byte[] expected, string context) =>
        Require(expected == null ? actual == null : actual != null && actual.AsSpan().SequenceEqual(expected),
            $"{context}: unexpected payload.");

    private static void Reject(Func<byte[]> operation, string context)
    {
        try { operation(); }
        catch (ArgumentException) { return; }
        throw new InvalidOperationException($"{context}: expected ArgumentException.");
    }

    private static void Require(bool expected, string message)
    {
        if (!expected)
            throw new InvalidOperationException(message);
    }
}
