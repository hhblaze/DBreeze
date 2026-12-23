using DBreeze.Utils;
using CompressionMode = DBreeze.Utils.Compression.eCompressionMethod;

internal static class BiserUnsignedTests
{
    internal static void Run()
    {
        Scalars();
        JavaScriptIntegers();
        Collections(CompressionMode.NoCompression);
        Collections(CompressionMode.Gzip);
        Boundaries();
    }

    private static void Check(bool ok, string step)
    {
        if (!ok) throw new InvalidOperationException("Biser unsigned: " + step);
    }

    private static void Invalid(Action read)
    {
        try { read(); }
        catch (FormatException) { return; }
        throw new InvalidOperationException("Expected a malformed Biser field");
    }

    private static void JavaScriptIntegers()
    {
        const ulong limit = 999_999_999_999_999UL;
        foreach (ulong value in new ulong[] { 0, 1, 63, 64, 8191, 8192, uint.MaxValue, limit - 1, limit })
        {
            byte[] data = new Biser.Encoder().JSAdd(value).Encode();
            Check(data.SequenceEqual(new Biser.Encoder().JSAdd((long)value).Encode()), "JS wire bytes");
            Check(new Biser.Decoder(data).JSGetLong() == (long)value, "JS round trip");
        }

        // Every rejected write must leave the preceding and following fields intact.
        var encoder = new Biser.Encoder().JSAdd(-(long)limit);
        foreach (ulong value in new ulong[] {
            limit + 1, (ulong)long.MaxValue, 1UL << 63, ulong.MaxValue - limit,
            ulong.MaxValue - limit + 1, ulong.MaxValue - 1, ulong.MaxValue })
        {
            try { encoder.JSAdd(value); }
            catch (Exception ex) when (ex.GetType() == typeof(Exception) && ex.Message.Contains("out of range"))
            {
                continue;
            }
            throw new InvalidOperationException("Accepted out-of-range JS integer " + value);
        }
        byte[] stream = encoder.JSAdd(limit).Encode();
        Check(stream.SequenceEqual(new Biser.Encoder().JSAdd(-(long)limit).JSAdd((long)limit).Encode()),
            "JS rejection changed stream");
        Check(new Biser.Decoder([1]).JSGetLong() == -1, "legacy signed JS field");
        Check(new Biser.Decoder(new Biser.Encoder().Add(ulong.MaxValue).Encode()).GetULong() == ulong.MaxValue,
            "full-width binary field");
    }

    private static void Scalars()
    {
        var encoded = new Biser.Encoder();
        for (int i = 0; i <= ushort.MaxValue; i++)
            encoded.Add((ushort)i).Add((ushort?)i).Add((ushort?)null).Add(unchecked((short)i));
        var input = new Biser.Decoder(encoded.Encode());
        for (int i = 0; i <= ushort.MaxValue; i++)
        {
            Check(input.GetUShort() == i && input.GetUShort_NULL() == i, "UInt16 round trip");
            Check(input.GetUShort_NULL() == null && input.GetShort() == unchecked((short)i), "next field");
        }
        Check(input.GetUShort() == 0 && input.GetUShort_NULL() == null, "absent trailing fields");
        var legacy = new Biser.Decoder([1, 0, 0xFF, 0xFF, 3, 1, 1]);
        Check(legacy.GetUShort() == 1 && legacy.GetUShort_NULL() == 65535 &&
            legacy.GetUShort_NULL() == null && legacy.GetShort() == -1, "legacy bytes");
        Invalid(() => new Biser.Decoder([0x80]).GetUShort());
        Invalid(() => new Biser.Decoder([0x80, 0x80, 4]).GetUShort());
        Invalid(() => new Biser.Decoder([0]).GetUShort_NULL());
        Invalid(() => new Biser.Decoder([0, 0x80]).GetUShort_NULL());
        Invalid(() => new Biser.Decoder([2, 1]).GetUShort_NULL());
    }

    private static void Collections(CompressionMode compression)
    {
        uint[] keys = [0, 127, 128, 16383, 16384, 2097151, 2097152, 268435455,
                       268435456, 2147483648, uint.MaxValue, 1];
        var map = keys.ToDictionary(k => k, BitConverter.GetBytes);
        map[0] = [];
        map[1] = null;
        map[uint.MaxValue] = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        Dictionary<uint, byte[]> copy = new();
        map.Encode_DICT_PROTO_UINT_BYTEARRAY(compression).Decode_DICT_PROTO_UINT_BYTEARRAY(copy, compression);
        Check(copy.Count == keys.Length && copy[0] == null && copy[1] == null, "map null");
        foreach (var k in keys.Where(k => k > 1))
            Check(copy[k].SequenceEqual(map[k]), "map key");
        Dictionary<string, HashSet<uint>> sets = new() { [""] = [], ["Ω"] = [.. keys], ["end"] = [1] };
        Dictionary<string, HashSet<uint>> decodedSets = new();
        sets.Encode_DICT_PROTO_STRING_UINTHASHSET(compression).Decode_DICT_PROTO_STRING_UINTHASHSET(decodedSets, compression);
        Check(sets.All(pair => pair.Value.SetEquals(decodedSets[pair.Key])), "sets");
        Dictionary<string, List<byte[]>> blobs = new() { ["a"] = [], [""] = [[13], [], null] };
        Dictionary<string, List<byte[]>> decoded = new();
        blobs.Encode_DICT_PROTO_STRING_BYTEARRAYHASHSET(compression).Decode_DICT_PROTO_STRING_BYTEARRAYHASHSET(decoded, compression);
        Check(decoded["a"].Count == 0 && decoded[""].Count == 3 && decoded[""][0][0] == 13 &&
              decoded[""][1].Length == 0 && decoded[""][2].Length == 0, "last empty element");
    }

    private static void Boundaries()
    {
        byte[] key = [0xFF, 0xFF, 0xFF, 0xFF, 15];
        var one = new Dictionary<uint, byte[]> { [uint.MaxValue] = [7] };
        Check(one.Encode_DICT_PROTO_UINT_BYTEARRAY().AsSpan().SequenceEqual((byte[])[.. key, 1, 7]), "wire bytes");
        foreach (byte[] part in new byte[][] {
            [0x80], [0x80, 0x80, 0x80, 0x80], [0x80, 0x80, 0x80, 0x80, 16],
            [0x80, 0x80, 0x80, 0x80, 0x80, 0] })
        {
            Invalid(() => part.Decode_DICT_PROTO_UINT_BYTEARRAY(new Dictionary<uint, byte[]>()));
            byte[] set = [0, 1, .. part];
            Invalid(() => set.Decode_DICT_PROTO_STRING_UINTHASHSET(new Dictionary<string, HashSet<uint>>()));
        }
        Dictionary<uint, byte[]> partial = new();
        byte[] shortValue = [1, 1, 9, 2, 2, 5];
        Invalid(() => shortValue.Decode_DICT_PROTO_UINT_BYTEARRAY(partial));
        Check(partial.Count == 1 && partial[1][0] == 9, "complete entries survive");
        byte[] large = [1, .. key];
        Invalid(() => large.Decode_DICT_PROTO_UINT_BYTEARRAY(new Dictionary<uint, byte[]>()));
        byte[] shortBlob = [0, 1, 2, 7];
        Invalid(() => shortBlob.Decode_DICT_PROTO_STRING_BYTEARRAYHASHSET(new Dictionary<string, List<byte[]>>()));
        byte[] missingCount = [1, 97];
        Invalid(() => missingCount.Decode_DICT_PROTO_STRING_UINTHASHSET(new Dictionary<string, HashSet<uint>>()));
        Invalid(() => Biser.Decode_PROTO_ListByteArray([10, 3, 7]));
        Invalid(() => Biser.Decode_PROTO_ListByteArray([99, 0]));
        Check(Biser.Decode_PROTO_ListByteArray(null) == null && Biser.Decode_PROTO_ListByteArray([]).Count == 0,
            "empty list");
        var list = Biser.Decode_PROTO_ListByteArray([10, 0, 10, 1, 7, 10, 0]);
        Check(list.Count == 3 && list[0].Length == 0 && list[1][0] == 7 && list[2].Length == 0, "list");
    }
}
