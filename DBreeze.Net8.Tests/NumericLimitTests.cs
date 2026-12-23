using DBreeze;
using DBreeze.Utils;
using B = DBreeze.Utils.BytesProcessing;
using C = DBreeze.DataTypes.DataTypesConvertor;

internal static class NumericLimitTests
{
    private static void Check(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!ok) throw new Exception($"Numeric limit assertion failed at line {line}");
    }

    private static T Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T ex) when (ex.GetType() == typeof(T)) { return ex; }
        throw new Exception($"Expected {typeof(T).Name}");
    }

    private sealed class Reordered : List<byte[]>, IEnumerable<byte[]>
    {
        IEnumerator<byte[]> IEnumerable<byte[]>.GetEnumerator()
        {
            for (int i = Count - 1; i >= 0; i--) yield return this[i];
        }
    }

    private sealed class ShortSecondPass : List<byte[]>, IEnumerable<byte[]>
    {
        private int pass;
        IEnumerator<byte[]> IEnumerable<byte[]>.GetEnumerator()
        {
            if (++pass == 1) yield return this[0];
        }
    }

    private static void Concatenation()
    {
        byte[] prefix = [7];
        byte[][] pieces = [[1], null, [], [2,3]];
        foreach (IList<byte[]> source in new IList<byte[]>[] { pieces, pieces.ToList(), Array.AsReadOnly(pieces) })
        {
            Check(B.Concat(source).SequenceEqual(new byte[] { 1,2,3 }));
            Check(prefix.ConcatMany(source).SequenceEqual(new byte[] { 7,1,2,3 }));
        }
        Check(prefix.ConcatMany(pieces).SequenceEqual(new byte[] { 7,1,2,3 }));
        Check(B.Concat(new Reordered { new byte[] { 1 }, new byte[] { 2 } }).SequenceEqual(new byte[] { 2,1 }));
        Throws<InvalidOperationException>(() => B.Concat(new ShortSecondPass { new byte[] { 1 } }));
        Throws<NullReferenceException>(() => B.Concat((IList<byte[]>)null));
        Throws<NullReferenceException>(() => prefix.ConcatMany((byte[][])null));
        byte[] block = new byte[65536];
        foreach (long size in new long[] { Array.MaxLength + 1L, int.MaxValue, 1L << 31, 1L << 32, (1L << 32) + 3 })
        {
            var list = Enumerable.Repeat(block, (int)(size / block.Length)).ToList();
            list.Add(new byte[(int)(size % block.Length)]);
            var array = list.ToArray();
            Throws<ArgumentOutOfRangeException>(() => B.ConcatMany([], array));
            foreach (IList<byte[]> parts in new IList<byte[]>[] { array, list, list.AsReadOnly() })
            {
                Throws<ArgumentOutOfRangeException>(() => B.Concat(parts));
                Throws<ArgumentOutOfRangeException>(() => B.ConcatMany([], parts));
            }
        }
        var near = Enumerable.Repeat(block, Array.MaxLength / block.Length).ToArray();
        Throws<ArgumentOutOfRangeException>(() => block.ConcatMany(near));
        Throws<ArgumentOutOfRangeException>(() => block.ConcatMany(near.ToList()));
    }

    private static void Doubles()
    {
        double[] input = [1.25, -0.0, BitConverter.Int64BitsToDouble(0x7ff8000000000035L), 89.125];
        byte[] bytes = input.DoubleArrayToByteArray();
        Check(bytes.Length == input.Length * sizeof(double));
        Check(bytes.AsSpan().SequenceEqual(System.Runtime.InteropServices.MemoryMarshal.AsBytes(input.AsSpan())));
        Check(bytes.SequenceEqual(bytes.ByteArrayToDoubleArray().DoubleArrayToByteArray()));
        Check(Array.Empty<double>().DoubleArrayToByteArray().Length == 0);
        Throws<NullReferenceException>(() => B.DoubleArrayToByteArray(null));
        Throws<NullReferenceException>(() => B.ByteArrayToDoubleArray(null));
        for (int i = 1; i < 8; i++)
            Throws<ArgumentException>(() => new byte[8 + i].ByteArrayToDoubleArray());

        // Reserve 4 GiB only on a dedicated 64-bit run with enough commit space.
        if (Environment.GetEnvironmentVariable("DBREEZE_TEST_LARGE_DOUBLES") == "1")
        {
            double[] large = GC.AllocateUninitializedArray<double>((1 << 29) + 3);
            large[^1] = 89.125;
            Check(Throws<ArgumentOutOfRangeException>(() => large.DoubleArrayToByteArray()).ParamName == "doubleArray");
        }
    }

    internal static void Run(string root)
    {
        Concatenation();
        Doubles();
        string home = Path.Combine(root, Guid.NewGuid().ToString("N"));
        using (var db = new DBreezeEngine(home))
        using (var tx = db.GetTransaction())
        {
            tx.Insert("numbers", 1, 23);
            foreach (float f in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
            {
                Check(Throws<ArgumentOutOfRangeException>(() => C.ConvertKey(f)).ParamName == "input");
                Throws<ArgumentOutOfRangeException>(() => ((float?)f).To_5_bytes_array_BigEndian());
                Throws<ArgumentOutOfRangeException>(() => tx.Insert("numbers", f, 1));
                Throws<ArgumentOutOfRangeException>(() => tx.Insert<float, float?>("numbers", 2f, f));
                Throws<ArgumentException>(() => C.ConvertKey((double)f));
                Throws<ArgumentException>(() => ((double?)f).To_10_bytes_array_BigEndian());
                Throws<ArgumentException>(() => tx.Insert("numbers", (double)f, 1));
                Throws<ArgumentException>(() => tx.Insert<int, double?>("numbers", 2, f));
            }
            tx.Insert("numbers", 3, 45);
            tx.Commit();
        }
        using var reopened = new DBreezeEngine(home);
        using var read = reopened.GetTransaction();
        Check(read.Count("numbers") == 2);
        Check(read.Select<int,int>("numbers", 1).Value == 23);
        Check(read.Select<int,int>("numbers", 3).Value == 45);
    }
}
