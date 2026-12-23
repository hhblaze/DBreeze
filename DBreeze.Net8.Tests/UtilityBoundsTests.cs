using System.Buffers.Binary;
using DBreeze;
using DBreeze.Utils;
using DBreeze.Utils.Hash;
using Filter = DBreeze.Utils.BloomFilter.Filter<int>;

internal static class UtilityBoundsTests
{
    internal static void Run()
    {
        Streams();
        Filters();
        Generators();
    }

    private static void Check(bool result, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!result) throw new Exception($"Utility assertion failed at line {line}");
    }

    private sealed class ShortRead(byte[] data, int limit) : MemoryStream(data)
    {
        public override int Read(byte[] buffer, int offset, int count) =>
            limit == 0 ? throw new IOException() : base.Read(buffer, offset, Math.Min(count, limit));
    }

    private static void Streams()
    {
        var saved = CustomSerializator.ByteArraySerializator;
        try
        {
            CustomSerializator.ByteArraySerializator = _ => throw new Exception("Unexpected conversion");
            using var broken = new ShortRead([1], 0);
            try { MurMurHash.MixedMurMurHash3_128_Stream(broken); throw new Exception("Read failure ignored"); }
            catch (IOException) { }
            Check(broken.CanRead);
            uint[] seeds = [42, 37, 26, 7];
            var source = new byte[32777];
            new Random(17).NextBytes(source);
            foreach (int length in new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 63, 64, 65, 16383, 16384, 16385, 32773 })
            {
                var data = source.AsSpan(4, length).ToArray();
                var expected = new byte[16];
                for (int i = 0; i < seeds.Length; i++)
                    BinaryPrimitives.WriteUInt32BigEndian(expected.AsSpan(i * 4), MurMurHash.MurmurHash3(data, seeds[i]));
                if (length == 0) Check(Convert.ToHexString(expected) == "087FCD5C9856074FB9CF699D18C9AEC4");
                Check(expected.SequenceEqual(MurMurHash.MixedMurMurHash3_128(data)));
                foreach (int limit in new[] { 1, 2, 3, 5, 7, 256, 16381, int.MaxValue })
                {
                    using var stream = new ShortRead(source[..(4 + length)], limit);
                    stream.Position = 4;
                    Check(expected.SequenceEqual(MurMurHash.MixedMurMurHash3_128_Stream(stream)));
                    Check(stream.CanRead && stream.Position == stream.Length);
                }
            }
        }
        finally { CustomSerializator.ByteArraySerializator = saved; }
    }

    private static int Secondary(int key)
    {
        unchecked
        {
            uint x = (uint)key;
            x = (x << 15) - x - 1;
            x ^= x >> 12;
            x *= 5;
            x ^= x >> 4;
            x *= 2057;
            return (int)(x ^ (x >> 16));
        }
    }

    private static void Filters()
    {
        static void Reject(Action create, string parameter)
        {
            try { create(); }
            catch (ArgumentOutOfRangeException e) when (e.ParamName == parameter) { return; }
            throw new Exception($"Accepted invalid {parameter}");
        }
        Reject(() => new Filter(10, float.NaN, null, 30, 2), "errorRate");
        Reject(() => new Filter(10, float.NaN, null), "errorRate");
        Reject(() => new Filter(10, 0), "errorRate");
        Reject(() => new Filter(10, 1), "errorRate");
        Reject(() => new Filter(10, 0.1f, null, 30, 0), "k");
        Reject(() => new Filter(10, 0.1f, null, 30, -1), "k");
        foreach (var filter in new[] { new Filter(1), new Filter(100, 0.999f, x => x) })
        {
            Check(!filter.Contains(42) && filter.Truthiness == 0);
            filter.Add(42);
            Check(filter.Contains(42) && filter.Truthiness > 0);
        }
        var actual = new Filter(200);
        var expected = new Filter(200, Secondary);
        int[] values = [0, -1, 1, int.MinValue, int.MaxValue, -5678, 87654];
        foreach (int value in values)
        {
            actual.Add(value);
            expected.Add(value);
            Check(actual.Truthiness == expected.Truthiness && actual.Contains(value));
        }
        for (int i = -5000; i < 5000; i++) Check(actual.Contains(i) == expected.Contains(i));
        var strings = new BloomFilter.Filter<string>(20);
        strings.Add("Москва");
        Check(strings.Contains("Москва") && strings.Truthiness > 0);
    }

    private static void Generators()
    {
        foreach (int used in Enumerable.Range(1, 65))
        {
            var a = new FastRandom(10);
            for (int i = 0; i < used; i++) a.NextBool();
            a.Reinitialise(-42);
            var b = new FastRandom(-42);
            for (int i = 0; i < 66; i++) Check(a.NextBool() == b.NextBool());
            Check(a.NextUInt() == b.NextUInt());
        }
        foreach (int seed in new[] { 212627165, -1473712547, 57513698, 481193629 })
        {
            var generator = new FastRandom(seed);
            Check(BitConverter.SingleToInt32Bits(generator.NextFloat()) == 0x3f7fffff);
            var control = new FastRandom(seed);
            control.NextUInt();
            Check(control.NextUInt() == generator.NextUInt());
        }
        foreach (var (lower, upper) in new[] { (int.MinValue, int.MaxValue), (-1, int.MaxValue), (int.MinValue, 0), (-512, 173), (4, 4) })
        {
            var actual = new FastRandom(7);
            var reference = new FastRandom(7);
            long width = (long)upper - lower;
            for (int i = 0; i < 4096; i++)
            {
                long offset = width > int.MaxValue
                    ? (long)((ulong)reference.NextUInt() * (ulong)width >> 32)
                    : (long)(reference.NextDouble() * width);
                Check(actual.Next(lower, upper) == lower + offset);
            }
            Check(actual.NextUInt() == reference.NextUInt());
        }
    }
}
