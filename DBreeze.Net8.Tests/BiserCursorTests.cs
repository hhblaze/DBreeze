using DBreeze.Utils;

internal static class BiserCursorTests
{
    internal static void Run()
    {
        foreach (int size in new[] { 0, 1, 127, 128, 129, 16383, 16384, 16385 })
            Bytes(size);
        Mixed();
        Nested();
        Completion();
        Fields();
    }

    private static void Check(bool value, string step)
    {
        if (!value) throw new InvalidOperationException("Biser cursor: " + step);
    }

    private static void Throws<T>(Action read) where T : Exception
    {
        try { read(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }

    private static void Bytes(int size)
    {
        byte[] source = Enumerable.Range(0, size).Select(i => (byte)(33 + i)).ToArray();
        var e = new Biser.Encoder();
        byte[] wire = e.Add(source, b => e.Add(b)).Add(4321).Encode();
        var d = new Biser.Decoder(wire);
        List<byte> result = new();
        d.GetCollection(d.GetByte, result);
        Check(result.SequenceEqual(source) && d.GetInt() == 4321, "list");
        d = new(wire);
        Check(!d.CheckNull(), "marker");
        HashSet<sbyte> set = new();
        d.GetCollection(d.GetSByte, set, true);
        Check(set.SetEquals(source.Select(b => (sbyte)b)) && d.GetInt() == 4321, "set");
        d = new(wire);
        Check(d.GetCollection().Select(row => row.GetByte()).SequenceEqual(source) &&
            d.GetInt() == 4321, "iterator");
    }

    private static void Mixed()
    {
        var e = new Biser.Encoder();
        byte[] wire = e.Add(Enumerable.Range(0, 64), i => e.Add((byte)(33 + i)).Add((uint)i))
            .Add((byte)165).Add((byte)90).Encode();
        var d = new Biser.Decoder(wire);
        Dictionary<byte, uint> map = new();
        d.GetCollection(d.GetByte, d.GetUInt, map);
        Check(map.Count == 64 && map.All(k => k.Key == k.Value + 33), "mixed fields");
        Check(d.GetByte() == 165 && d.GetByte() == 90, "dictionary tail");
        e = new();
        d = new(e.Add(Enumerable.Range(0, 16), i => e.JSAdd(i + 0.25)).Add(true).Encode());
        int count = 0;
        foreach (var row in d.GetCollection())
            Check(row.JSGetDouble() == count++ + 0.25, "JS double");
        Check(count == 16 && d.GetBool(), "JS tail");
    }

    private static void Nested()
    {
        byte[][] lists = [[7], [], [.. Enumerable.Range(0, 16384).Select(i => (byte)i)], [9, 8]];
        var e = new Biser.Encoder();
        var d = new Biser.Decoder(e.Add(lists, item => e.Add(item, b => e.Add(b))).Add(77).Encode());
        int n = 0;
        foreach (var row in d.GetCollection())
        {
            List<byte> bytes = new();
            row.GetCollection(row.GetByte, bytes);
            Check(bytes.SequenceEqual(lists[n++]), "nested bytes");
        }
        Check(n == lists.Length && d.GetInt() == 77, "nested tail");
        e = new();
        d = new(e.Add(lists, item => e.Add(item)).Add(15).Encode());
        n = 0;
        foreach (var row in d.GetCollection())
            Check(row.GetByteArray().SequenceEqual(lists[n++]), "byte array");
        Check(n == lists.Length && d.GetInt() == 15, "byte array tail");
    }

    private static void Completion()
    {
        var e = new Biser.Encoder();
        byte[] wire = e.Add(Enumerable.Range(0, 128), i => e.Add((byte)i)).Add(42).Encode();
        var d = new Biser.Decoder(wire);
        foreach (var row in d.GetCollection()) { Check(row.GetByte() == 0, "first"); break; }
        Check(d.GetInt() == 42, "break");
        d = new(wire);
        Throws<InvalidOperationException>(() => d.GetCollection(() => 1, new List<int>()));
        Check(d.GetInt() == 42, "no progress");
        d = new(wire);
        Throws<InvalidOperationException>(() => d.GetCollection().Count());
        Check(d.GetInt() == 42, "iterator progress");
        d = new(wire);
        Throws<ApplicationException>(() => d.GetCollection<int>(() => throw new ApplicationException(), new List<int>()));
        Check(d.GetInt() == 42, "callback");
        d = new(wire);
        Throws<ArgumentException>(() => d.GetCollection(() => 1, d.GetByte, new Dictionary<int, byte>()));
        Check(d.GetInt() == 42, "duplicate");
        d = new([0, 1, 128, 7]);
        Throws<FormatException>(() => d.GetCollection(d.GetUInt, new List<uint>()));
        Check(d.GetByte() == 7, "number crosses frame");
        d = new([0, 1, 1, 7]);
        Dictionary<byte, byte> map = new();
        Throws<FormatException>(() => d.GetCollection(d.GetByte, d.GetByte, map));
        Check(map.Count == 0 && d.GetByte() == 7, "no partial pair");
        d = new([0, 3, 0, 2, 1, 7]);
        Throws<FormatException>(() => d.GetCollection(d.GetByteArray, new List<byte[]>()));
        Check(d.GetByte() == 7, "byte array crosses frame");
        d = new([0, 3, 0, 2, 1, 7]);
        Throws<FormatException>(() => d.GetCollection().Select(row => row.GetCollection().First().GetByte()).ToList());
        Check(d.GetByte() == 7, "nested crosses frame");
    }

    private static void Fields()
    {
        var d = new Biser.Decoder([]);
        Check(d.GetInt() == 0 && d.GetDecimal() == 0 && d.GetByteArray() == null &&
            d.GetLong_NULL() == null && d.JSGetDouble() == 0 && d.JSGetBool(), "missing trailing fields");
        Throws<FormatException>(() => new Biser.Decoder([1, 129]).GetDecimal());
        Throws<FormatException>(() => new Biser.Decoder([1, 0, 0]).GetDecimal());
        Throws<FormatException>(() => new Biser.Decoder([0]).GetBool_NULL());
        Throws<FormatException>(() => new Biser.Decoder([0]).GetByteArray());
        Throws<FormatException>(() => new Biser.Decoder([0]).GetCollection().ToList());
        Throws<FormatException>(() => new Biser.Decoder([1]).JSGetDouble());
        d = new([0, 3, 7, 8]);
        Throws<FormatException>(() => d.GetByteArray());
        Check(d.GetByte() == 7 && d.GetByte() == 8, "payload unchanged");
        Check(new Biser.Decoder([0, 0]).GetByteArray().Length == 0, "empty at end");
        d = new(new Biser.Encoder().JSAdd(4294967297L).Add((byte)7).Encode());
        Throws<FormatException>(() => d.JSGetByteArray());
        Check(d.GetByte() == 7, "JS size");
        byte[] full = new Biser.Encoder().Add(ulong.MaxValue).Encode();
        Check(new Biser.Decoder(full).GetULong() == ulong.MaxValue &&
            Biser.ToTarget(full, 63) == ulong.MaxValue, "UInt64 max");
        for (int i = 1; i < full.Length; i++)
            Throws<FormatException>(() => new Biser.Decoder(full[..i]).GetULong());
        foreach (byte last in new byte[] { 2, 127, 128, 255 })
        {
            byte[] bad = [.. full[..9], last, 17];
            d = new(bad);
            Throws<FormatException>(() => d.GetULong());
            Check(d.GetByte() == 17, "tenth byte");
            Throws<ArgumentOutOfRangeException>(() => Biser.ToTarget(bad, 70));
        }
        Check(Biser.ToTarget([7, 0, 0, 0, 0, 0, 0, 0, 0, 255], 64) == 7, "unrelated tail");
        Check(Biser.ToTarget([255, 127, 99], 7) == 16383, "group shift");
        Throws<ArgumentOutOfRangeException>(() => Biser.ToTarget([128, 1], 6));
    }
}
