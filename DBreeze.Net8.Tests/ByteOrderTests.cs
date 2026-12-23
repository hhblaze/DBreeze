using System.Buffers.Binary;
using System.Text;
using DBreeze;
using DBreeze.Utils;
using B = DBreeze.Utils.BytesProcessing;

internal static class ByteOrderTests
{
    private static void Check(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!ok) throw new Exception($"Byte order assertion failed at line {line}");
    }

    internal static void Run(string root)
    {
        Search();
        Decrement();
        Range(root);
    }

    private static void Search()
    {
        var skip = Encoding.GetEncoding("us-ascii", new EncoderReplacementFallback(""), DecoderFallback.ExceptionFallback);
        byte[] source = "abc"u8.ToArray();
        void Find(byte[] input, string text, Encoding encoding, int expected)
        {
            Check(B.IndexOfStringInByteArray(input, text, encoding) == expected);
            Check(B.indexOfStringInByteArray(input, text, encoding) == expected);
        }

        Find(null, "a", null, -1);
        Find([], "a", null, -1);
        Find(source, null, null, -1);
        Find(source, "", null, -1);
        Find(source, "ф", skip, -1);
        Find(source, "фa", skip, 0);
        Find(source, "bфc", skip, 1);
        Find(source, "ф", Encoding.ASCII, -1);
        Find("фabc"u8.ToArray(), "a", Encoding.UTF8, 2);
        Check(B.IndexOfByteArray(source, skip.GetBytes("ф")) == -1);

        var strict = Encoding.GetEncoding("us-ascii", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        try { B.IndexOfStringInByteArray(source, "ф", strict); }
        catch (EncoderFallbackException) { return; }
        throw new Exception("Encoder fallback exception expected");
    }

    private static void Decrement()
    {
        Check(B.BytesAction_GoOneBitDown_NoArrayGrow_BigEndian(null) == null);
        Check(B.BytesAction_GoOneBitDown_NoArrayGrow_BigEndian([]) == null);
        var input = new byte[2];
        for (int n = 0; n <= ushort.MaxValue; n++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(input, (ushort)n);
            var prior = input.BytesAction_GoOneBitDown_NoArrayGrow_BigEndian();
            Check(BinaryPrimitives.ReadUInt16BigEndian(input) == n);
            if (n == 0) Check(prior == null);
            else
            {
                Check(prior.Length == 2 && BinaryPrimitives.ReadUInt16BigEndian(prior) == n - 1);
                Check(prior.BytesAction_GoOneBitUp_NoArrayGrow_BigEndian().SequenceEqual(input));
            }
        }

        foreach (int width in new[] { 1, 3, 8, 16, 31, 32, 33, 65, 4096 })
        {
            var key = new byte[width];
            Check(key.BytesAction_GoOneBitDown_NoArrayGrow_BigEndian() == null);
            foreach (int index in new[] { 0, width / 2, width - 1 })
            {
                key[index] = 1;
                var prior = key.BytesAction_GoOneBitDown_NoArrayGrow_BigEndian();
                Check(prior.Length == width && prior.AsSpan(0, index + 1).IndexOfAnyExcept((byte)0) < 0);
                Check(prior.AsSpan(index + 1).IndexOfAnyExcept(byte.MaxValue) < 0);
                Check(key[index] == 1);
                key[index] = 0;
            }
        }
    }

    private static void Range(string root)
    {
        string home = Path.Combine(root, "byte-order-" + Guid.NewGuid().ToString("N"));
        using (var db = new DBreezeEngine(home))
        using (var tx = db.GetTransaction())
        {
            foreach (int n in new[] { 0, 1, 2, 255, 256, 257 })
                tx.Insert<byte[], int>("keys", [(byte)(n >> 8), (byte)n], n);
            tx.Commit();
        }
        using var reopened = new DBreezeEngine(home);
        using var read = reopened.GetTransaction();
        byte[] bound = [0, 2];
        byte[] last = bound.BytesAction_GoOneBitDown_NoArrayGrow_BigEndian();
        Check(read.SelectForwardFromTo<byte[], int>("keys", [0, 0], true, last, true)
            .Select(row => row.Value).SequenceEqual(new[] { 0, 1 }));
    }
}
