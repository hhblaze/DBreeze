using DBreeze;
using DBreeze.Exceptions;
using DBreeze.Utils;
using C = DBreeze.DataTypes.DataTypesConvertor;

internal static class NullableEnumTests
{
    private enum I8 : sbyte { One = 1 }
    private enum U8 : byte { One = 1 }
    [Flags] private enum I16 : short { One = 1, Two = 2 }
    private enum U16 : ushort { One = 1 }
    private enum I32 : int { One = 1 }
    private enum U32 : uint { One = 1 }
    private enum I64 : long { One = 1 }
    private enum U64 : ulong { One = 1 }

    private static void Check(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!ok) throw new Exception($"Nullable enum assertion failed at line {line}");
    }

    private static void Unsupported(Action operation)
    {
        try { operation(); }
        catch (DBreezeException ex) when (ex.Message.StartsWith("Unsupported data type", StringComparison.Ordinal)) { return; }
        throw new Exception("Expected unsupported type");
    }

    private static void RoundTrip<E>(int width) where E : struct, Enum
    {
        Check(C.ConvertValue<E?>(null) == null && C.ConvertKey<E?>(null) == null);
        Check(C.ConvertBack<E?>(null) == null);
        foreach (ulong bits in new ulong[] { 0, 1, 3, 1UL << (8 * width - 1), ulong.MaxValue, long.MaxValue })
        {
            E value = (E)Enum.ToObject(typeof(E), bits);
            byte[] key = C.ConvertKey(value);
            Check(key.Length == width && C.ConvertKey<E?>(value).SequenceEqual(key));
            Check(C.ConvertValue<E?>(value).SequenceEqual(key));
            Check(C.ConvertBack<E?>(key).Equals(value));
            Check(C.ConvertBack<E>(C.ConvertValue<E?>(value)).Equals(value));
        }
        foreach (int length in new[] { width - 1, width + 1 })
        {
            try { C.ConvertBack<E?>(new byte[length]); }
            catch (InvalidOperationException) { continue; }
            throw new Exception($"Unexpected {typeof(E)} width {length}");
        }
    }

    internal static void Run(string root)
    {
        var oldWrite = CustomSerializator.ByteArraySerializator;
        var oldRead = CustomSerializator.ByteArrayDeSerializator;
        try
        {
            CustomSerializator.ByteArraySerializator = null;
            CustomSerializator.ByteArrayDeSerializator = null;
            RoundTrip<I8>(1);
            RoundTrip<U8>(1);
            RoundTrip<I16>(2);
            RoundTrip<U16>(2);
            RoundTrip<I32>(4);
            RoundTrip<U32>(4);
            RoundTrip<I64>(8);
            RoundTrip<U64>(8);
            Unsupported(() => C.ConvertKey<int?>(1));
            Check(Convert.ToHexString(C.ConvertKey<I16?>((I16)(-1))) == "7FFF");
            string home = Path.Combine(root, Guid.NewGuid().ToString("N"));
            using (var db = new DBreezeEngine(home))
            using (var tx = db.GetTransaction())
            {
                tx.SynchronizeTables("items", "outer");
                tx.Insert<I16?, I16?>("items", I16.One, I16.One | I16.Two);
                tx.Insert<I16?, I16?>("items", (I16)(-1), null);
                tx.Insert<I16?, I16?>("items", 0, 0);
                bool rejected = false;
                try { tx.Insert<I16?, I16?>("items", null, I16.One); }
                catch (DBreezeException ex) when (ex.Message == "Key can't be NULL!") { rejected = true; }
                Check(rejected);
                tx.InsertTable("outer", 1, 0).Insert<I16?, I16?>((I16)(-1), I16.One);
                tx.Commit();
            }

            using var reopened = new DBreezeEngine(home);
            using var read = reopened.GetTransaction();
            var rows = read.SelectForward<I16?, I16?>("items").ToArray();
            Check(rows.Length == 3 && rows[0].Key == (I16)(-1) && rows[0].Value == null);
            Check(rows[1].Key == 0 && rows[1].Value == 0);
            Check(rows[2].Key == I16.One && rows[2].Value == (I16.One | I16.Two));
            Check(read.Select<I16, I16>("items", I16.One).Value == (I16)3);
            Check(read.SelectTable("outer", 1, 0).Select<I16?, I16?>((I16)(-1)).Value == I16.One);

            // A custom format can even have the same width as the native one.
            int writes = 0, reads = 0;
            CustomSerializator.ByteArraySerializator = o =>
            {
                Check(o is I16.One);
                writes++;
                return [0x12, 0x34];
            };
            Unsupported(() => C.ConvertBack<I16?>([0x12, 0x34]));
            CustomSerializator.ByteArrayDeSerializator = (bytes, type) =>
            {
                Check(type == typeof(I16?) && bytes.AsSpan().SequenceEqual(new byte[] { 0x12, 0x34 }));
                reads++;
                return I16.One;
            };
            read.Insert<I16?, I16?>("custom", I16.Two, I16.One);
            read.Commit();
            var row = read.Select<I16?, I16?>("custom", I16.Two);
            Check(row.Exists && row.Key == I16.Two && row.Value == I16.One);
            Check(C.ConvertBack<I16?>(null) == null && C.ConvertValue<I16?>(null) == null);
            Check(writes == 1 && reads == 1);
            CustomSerializator.ByteArraySerializator = null;
            Unsupported(() => C.ConvertValue<I16?>(I16.One));
            Check(C.ConvertBack<I16?>([0x12, 0x34]) == I16.One && reads == 2);
        }
        finally
        {
            CustomSerializator.ByteArraySerializator = oldWrite;
            CustomSerializator.ByteArrayDeSerializator = oldRead;
        }
    }
}
