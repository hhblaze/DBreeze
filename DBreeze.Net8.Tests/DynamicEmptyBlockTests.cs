using System.Buffers.Binary;
using DBreeze;
using DBreeze.DataTypes;
using DBreeze.Storage.RemoteInstance;
using DBreeze.Transactions;
using Mode = DBreeze.DBreezeConfiguration.eStorage;

internal static class DynamicEmptyBlockTests
{
    private enum BlockKind { Ordinary, Nested, Fixed }

    private sealed class Loopback(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] request) => handler.ParseProtocol(request);
    }

    private static readonly byte[] Initial = [1, 2, 3, 4, 5, 6];
    private static readonly byte[] Shorter = [81, 82, 83];
    private static readonly byte[] ReservedBytes = [81, 82, 83, 4, 5, 6];
    private static readonly byte[] WithinCapacity = [90, 91, 92, 93, 94, 95];
    private static readonly byte[] BeyondCapacity = [90, 91, 92, 93, 94, 95, 96];
    private static readonly byte[] Empty = Array.Empty<byte>();

    internal static void Run(string testRoot)
    {
        var failures = new List<Exception>();
        foreach (var storage in Enum.GetValues<Mode>())
        foreach (var kind in Enum.GetValues<BlockKind>())
        {
            try
            {
                string path = Directory.CreateDirectory(Path.Combine(testRoot,
                    $"dynamic-empty-{storage}-{kind}-{Guid.NewGuid():N}")).FullName;
                bool remote = storage == Mode.RemoteInstance;
                using var server = remote ? new RemoteTablesHandler(Path.Combine(path, "server")) : null;
                using var config = new DBreezeConfiguration
                {
                    Storage = storage,
                    DBreezeDataFolderName = remote ? "db" : path,
                    RICommunicator = remote ? new Loopback(server) : null
                };
                using DBreezeEngine db = remote ? new DBreezeRemoteEngine(config) : new DBreezeEngine(config);
                Exercise(db, kind);
            }
            catch (Exception ex)
            {
                failures.Add(new InvalidOperationException($"{storage}, {kind} block.", ex));
            }
        }

        if (failures.Count != 0)
            throw new AggregateException("Dynamic empty block regression.", failures);
    }

    private static void Exercise(DBreezeEngine db, BlockKind kind)
    {
        const int Reserved = 1, NewEmpty = 2, NewNull = 3, RolledBackEmpty = 4;
        byte[] originalDescriptor = null;
        byte[] newEmptyDescriptor = null;
        ulong address = 0;

        InTransaction(true, (tx, blocks) =>
        {
            blocks.Write(Reserved, Initial);
            blocks.Write(NewEmpty, Empty);
            blocks.Write(NewNull, null);
            originalDescriptor = blocks.Check(Reserved, Initial, Initial.Length);
            address = Address(originalDescriptor);
            newEmptyDescriptor = blocks.Check(NewEmpty, Empty, 0);
            blocks.Check(NewNull, null, 0, address: 0);
            tx.Commit();
        });

        InTransaction(true, (tx, blocks) =>
        {
            blocks.Check(NewEmpty, Empty, 0, Address(newEmptyDescriptor));
            blocks.Check(NewNull, null, 0, address: 0);
            blocks.Write(Reserved, null);
            blocks.Check(Reserved, null, Initial.Length, address);
            blocks.Write(Reserved, Shorter);
            blocks.Check(Reserved, Shorter, Initial.Length, address);
            tx.Commit();
        });

        InTransaction(true, (tx, blocks) =>
        {
            blocks.Write(Reserved, Empty);
            blocks.Check(Reserved, Empty, Initial.Length, address);
            blocks.Write(RolledBackEmpty, Empty);
            blocks.Check(RolledBackEmpty, Empty, 0);
            tx.Rollback();
        });

        InTransaction(true, (tx, blocks) =>
        {
            blocks.Check(Reserved, Shorter, Initial.Length, address);
            Require(blocks.Reference(RolledBackEmpty) == null, "Rollback retained a newly created empty block reference.");
            blocks.Write(Reserved, Empty);
            blocks.Check(Reserved, Empty, Initial.Length, address);
            tx.Commit();
        });

        InTransaction(false, (_, blocks) =>
        {
            blocks.Check(Reserved, Empty, Initial.Length, address);
            blocks.Check(NewEmpty, Empty, 0, Address(newEmptyDescriptor));
            blocks.Check(NewNull, null, 0, address: 0);
            // The original descriptor still reads the physical reservation beyond logical length zero.
            CheckValue(blocks.ReadDynamic(originalDescriptor), ReservedBytes, "Reserved bytes after empty commit");
        });

        ulong newAddress = 0;
        InTransaction(true, (tx, blocks) =>
        {
            blocks.Write(Reserved, WithinCapacity);
            blocks.Check(Reserved, WithinCapacity, Initial.Length, address);
            blocks.Write(Reserved, BeyondCapacity);
            newAddress = Address(blocks.Check(Reserved, BeyondCapacity, BeyondCapacity.Length));
            Require(newAddress != address, "Growth past the reserve reused its address.");
            blocks.Write(NewEmpty, Shorter);
            var grownEmpty = blocks.Check(NewEmpty, Shorter, Shorter.Length);
            Require(Address(grownEmpty) != Address(newEmptyDescriptor), "Growth of a zero-capacity block reused its address.");
            tx.Commit();
        });

        InTransaction(false, (_, blocks) =>
        {
            blocks.Check(Reserved, BeyondCapacity, BeyondCapacity.Length, newAddress);
            blocks.Check(NewEmpty, Shorter, Shorter.Length);
            blocks.Check(NewNull, null, 0, address: 0);
        });

        void InTransaction(bool writable, Action<Transaction, BlockTable> action)
        {
            using var tx = db.GetTransaction();
            using var blocks = new BlockTable(tx, kind, writable);
            action(tx, blocks);
        }
    }

    private sealed class BlockTable : IDisposable
    {
        private const string Table = "dynamic-empty";
        private readonly Transaction _tx;
        private readonly NestedTable _child;
        private readonly bool _fixed;

        internal BlockTable(Transaction tx, BlockKind kind, bool writable)
        {
            _tx = tx;
            _fixed = kind == BlockKind.Fixed;
            if (kind == BlockKind.Nested)
                _child = writable ? tx.InsertTable(Table, 11, 0) : tx.SelectTable(Table, 11, 0);
        }

        internal byte[] Reference(int key)
        {
            var row = _child == null ? _tx.Select<int, byte[]>(Table, key) : _child.Select<int, byte[]>(key);
            return row.Exists ? row.Value : null;
        }

        internal void Write(int key, byte[] value)
        {
            byte[] previous = Reference(key);
            if (_fixed)
            {
                byte[] current = _tx.InsertDataBlockWithFixedAddress(Table, previous, value);
                if (previous == null)
                    _tx.Insert(Table, key, current);
                else
                    Require(previous.AsSpan().SequenceEqual(current), $"Block {key} changed its fixed address.");
            }
            else if (_child != null)
                _child.Insert(key, _child.InsertDataBlock(previous, value));
            else
                _tx.Insert(Table, key, _tx.InsertDataBlock(Table, previous, value));
        }

        internal byte[] ReadDynamic(byte[] descriptor) => _child == null
            ? _tx.SelectDataBlock(Table, descriptor)
            : _child.SelectDataBlock(descriptor);

        internal byte[] Check(int key, byte[] expected, int capacity, ulong? address = null)
        {
            byte[] reference = Reference(key);
            Require(reference?.Length == 16, $"Block {key} reference must contain 16 bytes.");
            byte[] descriptor = _fixed ? ReadDynamic(reference) : reference;
            Require(descriptor?.Length == 16, $"Block {key} descriptor must contain 16 bytes.");
            ulong actualAddress = Address(descriptor);
            Require(address.HasValue ? actualAddress == address : actualAddress != 0,
                $"Block {key} has address {actualAddress}, expected {address?.ToString() ?? "a nonzero address"}.");
            Require(BinaryPrimitives.ReadUInt32BigEndian(descriptor.AsSpan(8, 4)) == (uint)capacity,
                $"Block {key} has an unexpected reserved capacity.");
            uint length = expected == null ? 0x80000000u : (uint)expected.Length;
            Require(BinaryPrimitives.ReadUInt32BigEndian(descriptor.AsSpan(12, 4)) == length,
                $"Block {key} has an unexpected encoded logical length.");
            byte[] actual = _fixed ? _tx.SelectDataBlockWithFixedAddress<byte[]>(Table, reference) : ReadDynamic(descriptor);
            CheckValue(actual, expected, $"Block {key} payload");
            return descriptor;
        }

        public void Dispose() => _child?.Dispose();
    }

    private static ulong Address(byte[] descriptor) => BinaryPrimitives.ReadUInt64BigEndian(descriptor);

    private static void CheckValue(byte[] actual, byte[] expected, string context)
    {
        Require(expected == null ? actual == null : actual != null && actual.AsSpan().SequenceEqual(expected),
            $"{context}. Expected {Hex(expected)}, got {Hex(actual)}.");

        static string Hex(byte[] value) => value == null ? "null" : $"[{Convert.ToHexString(value)}]";
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
