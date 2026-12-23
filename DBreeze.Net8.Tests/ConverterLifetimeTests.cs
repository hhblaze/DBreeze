using DBreeze;
using DBreeze.Exceptions;
using DBreeze.Utils;
using C = DBreeze.DataTypes.DataTypesConvertor;

internal static class ConverterLifetimeTests
{
    private enum Code : int { Seven = 7 }
    private sealed record Payload(byte Value);

    private static void Check(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!ok) throw new Exception($"Converter lifetime assertion failed at line {line}");
    }

    private static void RejectWidth(Action action)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Width mismatch accepted");
    }

    internal static void Run(string root)
    {
        var oldWrite = CustomSerializator.ByteArraySerializator;
        var oldRead = CustomSerializator.ByteArrayDeSerializator;
        var home = Path.Combine(root, Guid.NewGuid().ToString("N"));
        var second = Path.Combine(root, Guid.NewGuid().ToString("N"));
        var writes = 0;
        var reads = 0;
        try
        {
            CustomSerializator.ByteArraySerializator = value =>
            {
                if (value is not Payload payload) throw new Exception("Unexpected custom write");
                writes++;
                return [payload.Value];
            };
            CustomSerializator.ByteArrayDeSerializator = (bytes, type) =>
            {
                if (type != typeof(Payload)) throw new Exception("Unexpected custom read");
                reads++;
                return new Payload(bytes[0]);
            };

            // Run --converter-lifetime alone to exercise conversion before any engine opens.
            Check(C.ConvertBack<string>([65]) == "A");
            Check(C.ConvertKey(7).SequenceEqual(new byte[] { 128, 0, 0, 7 }));
            Check(C.ConvertBack<Code>(C.ConvertValue(Code.Seven)) == Code.Seven);
            Check(C.ConvertBack<int?>(C.ConvertValue<int?>(7)) == 7);
            Check(C.ConvertBack<Payload>(C.ConvertValue(new Payload(37))) == new Payload(37));

            Type integer = C.TYPE_INT, large = C.TYPE_LONG, obj = C.TYPE_OBJECT, text = C.TYPE_STRING;
            try
            {
                C.TYPE_INT = null;
                C.TYPE_LONG = typeof(int);
                C.TYPE_OBJECT = typeof(Payload);
                C.TYPE_STRING = typeof(uint);
                using var first = new DBreezeEngine(home);
                using var other = new DBreezeEngine(second);
                Check(C.TYPE_INT == null && C.TYPE_LONG == typeof(int));
                Check(C.ConvertBack<Payload>(C.ConvertValue(new Payload(38))) == new Payload(38));
                Check(writes == 2 && reads == 2);
                bool unsupported = false;
                try { C.ConvertBack<object>([65]); }
                catch (DBreezeException) { unsupported = true; }
                Check(unsupported);

                using (var tx = first.GetTransaction())
                {
                    bool rejected = false;
                    try { tx.ObjectGetNewIdentity<byte>("bad"); }
                    catch (Exception ex) when (ex.GetType() == typeof(Exception)
                        && ex.Message.Contains("not acceptable identity type")) { rejected = true; }
                    Check(rejected && !first.Scheme.IfUserTableExists("bad"));
                    Check(tx.ObjectGetNewIdentity<int>("id") == 1);
                    Check(tx.ObjectGetNewIdentity<long>("id", [1], 123) == 123L);
                    RejectWidth(() => tx.ObjectGetNewIdentity<int>("id", [1]));
                    RejectWidth(() => tx.ObjectGetNewIdentity<long>("id"));
                    tx.Commit();
                    Check(tx.ObjectGetNewIdentity<int>("id") == 2);
                    tx.Rollback();
                }
                using (var tx = other.GetTransaction())
                {
                    tx.Insert("id", 1, "other");
                    tx.Commit();
                    Check(tx.Select<int, string>("id", 1).Value == "other");
                }
            }
            finally
            {
                C.TYPE_INT = integer;
                C.TYPE_LONG = large;
                C.TYPE_OBJECT = obj;
                C.TYPE_STRING = text;
            }

            using var reopened = new DBreezeEngine(home);
            using var read = reopened.GetTransaction();
            RejectWidth(() => read.ObjectGetNewIdentity<short>("id"));
            RejectWidth(() => read.ObjectGetNewIdentity<uint>("id", [1]));
            read.Commit();
            Check(read.Select<byte[], int>("id", [0]).Value == 1);
            Check(read.Select<byte[], long>("id", [1]).Value == 123L);
            Check(read.ObjectGetNewIdentity<long>("id", [1]) == 124L);
            read.Commit();
            Check(writes == 2 && reads == 2);
        }
        finally
        {
            CustomSerializator.ByteArraySerializator = oldWrite;
            CustomSerializator.ByteArrayDeSerializator = oldRead;
        }
    }
}