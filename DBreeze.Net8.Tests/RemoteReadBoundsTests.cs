using DBreeze.Storage.RemoteInstance;
using System.Reflection;

internal static class RemoteReadBoundsTests
{
    private static readonly Type Commander = typeof(RemoteTablesHandler).Assembly.GetType(
        "DBreeze.Storage.RemoteInstance.RemoteInstanceCommander", throwOnError: true);

    private sealed class Link(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] packet) => handler.ParseProtocol(packet);
    }

    internal static void Run(string testRoot)
    {
        CheckValidators();
        string root = Path.Combine(testRoot, "remote-read-bounds-" + Guid.NewGuid().ToString("N"));
        using var handler = new RemoteTablesHandler(root);
        var link = new Link(handler);
        object writer = Activator.CreateInstance(Commander, link);
        object reader = Activator.CreateInstance(Commander, link);
        Invoke(writer, "OpenRemoteTable", "storage");
        Invoke(reader, "OpenRemoteTable", "storage");

        string[] names = ["DataFile", "RollbackFile", "RollbackHelperFile"];
        for (int file = 0; file < names.Length; file++)
        {
            string name = names[file];
            byte[] written = Enumerable.Range(1, file + 3).Select(i => (byte)(i + 10 * file)).ToArray();
            CheckRead(reader, name, 0, 3, 0);
            Invoke(writer, name + "Write", written, 0, written.Length, true);
            Equal(written.Length, Get(writer, name + "Length"), name + " writer length");

            // The reader opened while the file was empty. Actual file length controls reads.
            Equal(0, Get(reader, name + "Length"), name + " open-time length");
            CheckRead(reader, name, 0, 0, 0);
            CheckRead(reader, name, 0, 2, 2, written[..2]);
            CheckRead(reader, name, 2, 5, written.Length - 2, written[2..]);
            CheckRead(reader, name, written.Length, 5, 0);
            CheckRead(reader, name, long.MaxValue, 1, 0);
        }

        for (int file = 0; file < names.Length; file++)
        {
            Equal(file + 3, Get(writer, names[file] + "Position"), names[file] + " writer position");
            Equal(long.MaxValue, Get(reader, names[file] + "Position"), names[file] + " reader position");
        }

        Invoke(reader, "CloseRemoteTable");
        Invoke(reader, "OpenRemoteTable", "storage");
        for (int file = 0; file < names.Length; file++)
        {
            Equal(file + 3, Get(reader, names[file] + "Length"), names[file] + " reopened length");
            Equal(0, Get(reader, names[file] + "Position"), names[file] + " reopened position");
        }

        // Both readers see growth and overwrites through the same server handle.
        CheckRead(reader, "DataFile", 0, 3, 3, [1, 2, 3]);
        Invoke(writer, "DataFileWrite", new byte[] { 4, 5 }, 0, 2, false);
        CheckRead(reader, "DataFile", 2, 5, 3, [3, 4, 5]);
        Commander.GetProperty("DataFilePosition").SetValue(writer, 0L);
        Invoke(writer, "DataFileWrite", new byte[] { 8 }, 0, 1, false);
        CheckRead(reader, "DataFile", 0, 5, 5, [8, 2, 3, 4, 5]);
        Invoke(writer, "RollbackFileRecreate");
        CheckRead(reader, "RollbackFile", 0, 4, 0);
        CheckRead(reader, "DataFile", 0, 5, 5, [8, 2, 3, 4, 5]);
        Invoke(reader, "CloseRemoteTable");
        Invoke(writer, "CloseRemoteTable");

        Invoke(reader, "OpenRemoteTable", "storage");
        CheckRead(reader, "DataFile", 0, 5, 5, [8, 2, 3, 4, 5]);
        Invoke(reader, "CloseRemoteTable");
    }

    private static void CheckValidators()
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        var checkLength = Commander.GetMethod("ValidateFileLength", flags).CreateDelegate<Func<long, long>>();
        var checkPosition = Commander.GetMethod("ValidateReadPosition", flags).CreateDelegate<Action<long, int>>();
        Equal(0, checkLength(0), "empty file length");
        Equal(long.MaxValue, checkLength(long.MaxValue), "largest file length");
        checkPosition(long.MaxValue, 0);
        checkPosition(long.MaxValue - 1, 1);
        Reject(() => checkLength(-1), "negative file length");
        Reject(() => checkPosition(long.MaxValue, 1), "unrepresentable read position");
    }

    private static void CheckRead(object reader, string name, long position, int requested, int expected, byte[] payload = null)
    {
        var property = Commander.GetProperty(name + "Position");
        property.SetValue(reader, position);
        byte[] buffer = Enumerable.Repeat((byte)255, 7).ToArray();
        Equal(expected, (int)Invoke(reader, name + "Read", buffer, 1, requested), name + " bytes read");
        Equal(position + expected, Get(reader, name + "Position"), name + " position");
        for (int i = 0; i < buffer.Length; i++)
            Equal(i > 0 && i <= expected ? payload[i - 1] : 255, buffer[i], name + " buffer");
    }

    private static long Get(object instance, string name) =>
        (long)Commander.GetProperty(name).GetValue(instance);

    private static object Invoke(object instance, string name, params object[] arguments) =>
        Commander.GetMethod(name).Invoke(instance, arguments);

    private static void Equal(long expected, long actual, string field)
    {
        if (actual != expected)
            throw new Exception($"{field}: expected {expected}, got {actual}.");
    }

    private static void Reject(Action action, string field)
    {
        try
        {
            action();
            throw new Exception($"Accepted {field}.");
        }
        catch (InvalidDataException) { }
    }
}