using DBreeze;
using DBreeze.DataTypes;
using DBreeze.Utils;
using System.Text;
using B = DBreeze.Utils.BytesProcessing;

internal static class BufferAllocationTests
{
    private static void Equal(byte[] actual, byte[] expected)
    {
        if (actual == null || !actual.AsSpan().SequenceEqual(expected))
            throw new InvalidDataException("Unexpected bytes");
    }

    private static void Check(bool ok)
    {
        if (!ok) throw new InvalidDataException("Unexpected field result");
    }

    internal static void Run()
    {
        var fields = new object[] { int.MinValue, 0u, (ushort)65535, (short)-7, 0L, ulong.MaxValue,
            DateTime.UnixEpoch, false, (byte)255, (sbyte)-128, "é🌳\uD800", '\uD800', '水',
            new byte[] { 4, 5 }, -12.345m, 1.25f, 0d, -2.5d, Guid.NewGuid() };
        var expected = new List<byte>();
        foreach (object part in fields)
        {
            var bytes = (byte[])typeof(DataTypesConvertor).GetMethods()
                .Single(x => x.Name == "ConvertValue" && x.IsGenericMethodDefinition)
                .MakeGenericMethod(part.GetType()).Invoke(null, new[] { part });
            expected.AddRange(bytes);
            Equal(B.ToBytes(new[] { part }), bytes);
        }
        Equal(B.ToBytes(fields), expected.ToArray());
        Equal(B.ToBytes(fields[0], fields[1..]), expected.ToArray());
        Equal(B.ToIndex(9, fields), new byte[] { 9 }.Concat(expected).ToArray());
        var source = new byte[] { 8, 9 };
        byte[] copy = B.ToBytes((object)source);
        source[0] = 7;
        Equal(copy, new byte[] { 8, 9 });
        Check(B.ToBytes(Array.Empty<object>()) == null && B.ToBytes((object)null, fields) == null);
        Equal(B.ToIndex((byte)2, (object[])null), new byte[] { 2 });
        Equal(B.ToIndex(7, new DbUTF8((string)null), "x"), new byte[] { 7, 120 });

        var serializer = CustomSerializator.ByteArraySerializator;
        try
        {
            int calls = 0;
            CustomSerializator.ByteArraySerializator = o =>
            {
                calls++;
                source[1] = 6;
                return new byte[] { 5 };
            };
            Equal(B.ToIndex(1, source, new Version()), new byte[] { 1, 7, 6, 5 });
            Check(calls == 1);
            try
            {
                _ = B.ToBytes(new object[] { double.NaN, new Version() });
                throw new InvalidDataException("NaN accepted");
            }
            catch (ArgumentException) { Check(calls == 1); }
        }
        finally { CustomSerializator.ByteArraySerializator = serializer; }

        foreach (var value in new[] { "", "ABCDx", "abcé", "abéz", "z🌳", "🌳!", "\uD800", "AA\uDC00z", "é\uD800🌳" })
        {
            foreach (bool ascii in new[] { true, false })
            {
                for (short n = 4; n < 13; n++)
                {
                    var bytes = value.To_FixedSizeColumn(n, ascii);
                    var full = (ascii ? Encoding.ASCII : Encoding.UTF8).GetBytes(value);
                    int length = Math.Min((int)n, full.Length);
                    if (!ascii)
                        while (length < full.Length && (full[length] & 192) == 128) length--;
                    var column = new byte[n + 2];
                    column[1] = (byte)length;
                    full.AsSpan(0, length).CopyTo(column.AsSpan(2));
                    Equal(bytes, column);
                    Check(bytes.From_FixedSizeColumn(ascii) == (ascii ? Encoding.ASCII : Encoding.UTF8).GetString(full, 0, length));
                }
            }
        }
        Equal(((string)null).To_FixedSizeColumn(4, false), new byte[] { 255, 255, 0, 0, 0, 0 });
        Check(new byte[] { 0, 9, 65 }.From_FixedSizeColumn(true) == "A");
        Check(new byte[] { 0, 216 }.To_Char() == '\uFFFD');
        Check(new byte[] { 0, 216, 0, 220 }.To_Char() == '\uD800');
        Check(new byte[] { 1, 0, 216 }.To_Char_NULL() == '\uFFFD');
        Check(((int?)int.MinValue).To_5_bytes_array_BigEndian().To_Int32_BigEndian_NULL() == int.MinValue);
        Check(((long?)long.MaxValue).To_9_bytes_array_BigEndian().To_Int64_BigEndian_NULL() == long.MaxValue);
        Check(((DateTime?)DateTime.MaxValue).To_9_bytes_array().To_DateTime_NULL() == DateTime.MaxValue);
        var hex = new byte[] { 1, 208, 171 };
        foreach (string sep in new[] { " ", "  x ", "\t-", "🌳", "\0", " \u00a0", "---" })
            Check(hex.ToBytesString(sep) == ("-" + BitConverter.ToString(hex)).Replace("-", sep).Trim());
        var rules = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["a"] = "b", ["b"] = "c" };
        Check("Aab".ReplaceMultiple(rules) == "Abc");
        rules["a"] = "d";
        Check("Aab".ReplaceMultiple(rules) == "Adc");
        rules["ab"] = "x";
        Check("Aab".ReplaceMultiple(rules) == "Ax");
        string large = "a" + new string('b', 1 << 20) + "\uD800";
        string flipped = large.ReverseString();
        Check(flipped[0] == '\uD800' && flipped[^1] == 'a' && flipped.ReverseString() == large);

        using var db = new DBreezeEngine(new DBreezeConfiguration { Storage = DBreezeConfiguration.eStorage.MEMORY });
        using var tx = db.GetTransaction();
        var tables = new HashSet<string> { "two", "one" };
        tx.SynchronizeTables("two", "one");
        foreach (string name in tables)
            foreach (long key in new[] { long.MinValue, -1L, 0L, long.MaxValue }) tx.Insert(name, key, key);
        tx.Commit();
        foreach (bool backward in new[] { false, true })
        {
            var rows = backward
                ? tx.Multi_SelectBackwardFromTo<long, long>(tables, long.MaxValue, true, long.MinValue, true)
                : tx.Multi_SelectForwardFromTo<long, long>(tables, long.MinValue, true, long.MaxValue, true);
            var results = rows.ToArray();
            Check(results.Length == 8);
            for (int i = 0; i < results.Length; i++)
            {
                long key = new[] { long.MinValue, -1L, 0L, long.MaxValue }[backward ? 3 - i / 2 : i / 2];
                Check(results[i].Key == key && results[i].Value == key && results[i].TableName == (i % 2 == 0 ? "two" : "one"));
            }
        }
    }
}
