using DBreeze;
using DBreeze.DataTypes;
using DBreeze.Storage.RemoteInstance;
using DBreeze.Transactions;
using Mode = DBreeze.DBreezeConfiguration.eStorage;

internal static class NestedSlotIndexTests
{
    private const string Table = "parents";
    private const string Independent = "side";
    private const string Unopened = "unopened";
    private const int Parent = 17;
    private const int Item = 29;
    private const uint LastRepresentable = int.MaxValue / 64 - 1;
    private const uint FirstUnrepresentable = LastRepresentable + 1;

    private sealed class Loopback(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] request) => handler.ParseProtocol(request);
    }

    internal static void Run(string testRoot)
    {
        foreach (Mode mode in Enum.GetValues<Mode>())
        {
            string path = Directory.CreateDirectory(Path.Combine(testRoot, "nested-index-" + Guid.NewGuid().ToString("N"))).FullName;
            bool remote = mode == Mode.RemoteInstance;
            using var server = remote ? new RemoteTablesHandler(Directory.CreateDirectory(Path.Combine(path, "server")).FullName) : null;
            using var config = new DBreezeConfiguration
            {
                Storage = mode,
                DBreezeDataFolderName = remote ? "db" : path,
                RICommunicator = remote ? new Loopback(server) : null
            };
            using DBreezeEngine engine = remote ? new DBreezeRemoteEngine(config) : new DBreezeEngine(config);
            Transaction Begin() => remote
                ? ((DBreezeRemoteEngine)engine).GetTransaction()
                : engine.GetTransaction();

            using (var tx = Begin())
            {
                tx.SynchronizeTables(Table, Independent);
                using var first = tx.InsertTable(Table, Parent, 0);
                using var second = tx.InsertTable(Table, Parent, 1);
                first.Insert(Item, 10);
                second.Insert(Item, 20);
                tx.Commit();

                first.Insert(Item, 11);
                second.Insert(Item, 21);
                tx.Insert(Independent, Item, 31);
                ExpectInvalid(() => tx.InsertTable(Unopened, Parent, FirstUnrepresentable));
                ExpectInvalid(() => tx.InsertTable(Table, Parent, FirstUnrepresentable));
                ExpectInvalid(() => first.GetTable(Item, FirstUnrepresentable));
                ExpectInvalid(() => first.Select<int, int>(Item).GetTable(FirstUnrepresentable));

                first.Insert(Item + 1, 12);
                tx.Commit();
            }

            Check(!engine.Scheme.IfUserTableExists(Unopened), "An invalid index created a table.");
            using var reader = Begin();
            using var readFirst = reader.SelectTable(Table, Parent, 0);
            using var readSecond = reader.SelectTable(Table, Parent, 1);
            Check(readFirst.Count() == 2 && readFirst.Select<int, int>(Item).Value == 11 &&
                readFirst.Select<int, int>(Item + 1).Value == 12, "Changes to the first slot were lost.");
            Check(readSecond.Count() == 1 && readSecond.Select<int, int>(Item).Value == 21,
                "Changes to the second slot were lost.");
            Check(reader.Select<int, int>(Independent, Item).Value == 31, "Changes to the independent table were lost.");

            CheckAbsent(reader.SelectTable(Table, Parent, LastRepresentable));
            CheckAbsent(reader.SelectTable(Table, Parent, FirstUnrepresentable));
            CheckAbsent(readFirst.GetTable(Item, FirstUnrepresentable));
            CheckAbsent(reader.Select<int, byte[]>(Table, Parent).GetTable(FirstUnrepresentable));
        }
    }

    private static void ExpectInvalid(Func<NestedTable> action)
    {
        try
        {
            using var child = action();
        }
        catch (ArgumentOutOfRangeException error) when (error.ParamName == "tableIndex" &&
            Equals(error.ActualValue, FirstUnrepresentable))
        {
            return;
        }

        throw new InvalidOperationException("The index outside the supported range was accepted for writing.");
    }

    private static void CheckAbsent(NestedTable table)
    {
        using (table)
            Check(table.Count() == 0 && !table.Select<int, int>(Item).Exists, "The slot should be absent.");
    }

    private static void Check(bool success, string message)
    {
        if (!success)
            throw new InvalidOperationException(message);
    }
}
