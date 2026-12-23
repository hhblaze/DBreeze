using DBreeze.Utils;
using System.IO.Compression;

internal static class StreamEndTests
{
    internal static void Run(string root)
    {
        byte[] abc = "ABC"u8.ToArray();
        byte[] empty = Array.Empty<byte>();
        Check(empty.GZip_Decompress() == null && empty.GZip_Compress().GZip_Decompress() == null);
        Check(empty.DecompressBytesBrotliDBreeze().Length == 0);
        Check(empty.CompressBytesBrotliDBreeze().DecompressBytesBrotliDBreeze().Length == 0);

        byte[] gzip = abc.GZip_Compress();
        byte[] more = "DEF"u8.ToArray().GZip_Compress();
        byte[] br = abc.CompressBytesBrotliDBreeze();
        Check(gzip.Concat(more).ToArray().GZip_Decompress().SequenceEqual("ABCDEF"u8.ToArray()));
        Check(gzip.Concat("tail"u8.ToArray()).ToArray().GZip_Decompress().SequenceEqual(abc));
        Check(br.Concat("tail"u8.ToArray()).ToArray().DecompressBytesBrotliDBreeze().SequenceEqual(abc));
        for (int i = 1; i < gzip.Length; i++)
        {
            Reject<InvalidDataException>(() => gzip[..i].GZip_Decompress());
            Reject<InvalidDataException>(() => more.Concat(gzip[..i]).ToArray().GZip_Decompress());
        }
        // An empty middle member is valid. Its CRC and length are still mandatory.
        byte[] emptyMember = empty.GZip_Compress();
        Check(gzip.Concat(emptyMember).Concat(more).ToArray().GZip_Decompress().SequenceEqual("ABCDEF"u8.ToArray()));
        Reject<InvalidDataException>(() => gzip.Concat(emptyMember[..^1]).ToArray().GZip_Decompress());

        // Exercise the GZipStream read boundary without assuming a particular
        // compressed representation. FEXTRA pads the header to the selected length.
        foreach (int total in new[] { 8191, 8192, 8193, 16384 })
        {
            int length = total - gzip.Length - 2;
            byte[] member = gzip[..10].Concat(new byte[] { (byte)length, (byte)(length >> 8) })
                .Concat(new byte[length]).Concat(gzip[10..]).ToArray();
            member[3] |= 4;
            Check(member.GZip_Decompress().SequenceEqual(abc));
            Check(member.Concat(more).ToArray().GZip_Decompress().SequenceEqual("ABCDEF"u8.ToArray()));
            Reject<InvalidDataException>(() => member[..^1].GZip_Decompress());
            Reject<InvalidDataException>(() => member.Concat(more[..^1]).ToArray().GZip_Decompress());
        }
        byte[] bad = (byte[])gzip.Clone();
        bad[^8] ^= 1;
        Reject<InvalidDataException>(() => bad.GZip_Decompress());
        for (int i = 1; i < br.Length; i++)
        {
            Reject<InvalidDataException>(() => br[..i].DecompressBytesBrotliDBreeze());
            Reject<InvalidDataException>(() => CompressionBrotli.DecompressBytesAsyncBrotliDBreeze(br[..i]).GetAwaiter().GetResult());
        }
        var stop = new CancellationToken(true);
        var task = CompressionBrotli.DecompressBytesAsyncBrotliDBreeze(br, stop);
        Check(task.IsCanceled);
        Reject<OperationCanceledException>(() => task.GetAwaiter().GetResult());
        Check(CompressionBrotli.DecompressBytesAsyncBrotliDBreeze(null, stop).IsFaulted);

        var cancelled = new MemoryStream(br);
        using var target = new MemoryStream();
        Reject<OperationCanceledException>(() => CompressionBrotli.DecompressStreamAsyncBrotliDBreeze(cancelled, target, stop).GetAwaiter().GetResult());
        Check(!cancelled.CanRead && target.CanWrite && target.Length == 0);

        var random = new Random(54);
        foreach (int n in new[] { 16383, 16384, 16385, 65535, 65536, 65537, 131072, 200003, 1179649 })
        {
            var data = new byte[n];
            random.NextBytes(data);
            foreach (byte[] bytes in new[] { data, new byte[n] })
            {
                byte[] g = bytes.GZip_Compress();
                Check(g.GZip_Decompress().SequenceEqual(bytes));
                Reject<InvalidDataException>(() => g[..^1].GZip_Decompress());
                Reject<InvalidDataException>(() => g[..^8].GZip_Decompress());
                byte[] b = bytes.CompressBytesBrotliDBreeze();
                Check(b.DecompressBytesBrotliDBreeze().SequenceEqual(bytes));
                Check(CompressionBrotli.DecompressBytesAsyncBrotliDBreeze(b).GetAwaiter().GetResult().SequenceEqual(bytes));
                Reject<InvalidDataException>(() => b[..^1].DecompressBytesBrotliDBreeze());
                StreamCase(b, bytes, n == 65535 ? 1 : 32767);
            }
        }
        FileCases(root);
    }

    private static void StreamCase(byte[] input, byte[] expected, int chunk)
    {
        using var target = new MemoryStream();
        var source = new Pieces(input, chunk);
        CompressionBrotli.DecompressStreamBrotliDBreeze(source, target);
        Check(!source.CanRead && target.CanWrite && target.ToArray().SequenceEqual(expected));
        var truncated = new Pieces(input[..^1], chunk);
        Reject<InvalidDataException>(() => CompressionBrotli.DecompressStreamAsyncBrotliDBreeze(truncated, target).GetAwaiter().GetResult());
        Check(!truncated.CanRead && target.CanWrite);
    }

    private static void FileCases(string root)
    {
        string dir = Directory.CreateDirectory(Path.Combine(root, "end-" + Guid.NewGuid().ToString("N"))).FullName;
        string input = Path.Combine(dir, "in.br");
        string output = Path.Combine(dir, "out");
        byte[] old = { 7, 11 };
        byte[] data = new byte[1572865];
        new Random(123).NextBytes(data);
        byte[] packed = data.CompressBytesBrotliDBreeze();
        File.WriteAllBytes(input, packed[..^1]);
        using var token = new CancellationTokenSource();
        foreach (bool present in new[] { false, true })
        {
            if (present) File.WriteAllBytes(output, old);
            Reject<InvalidDataException>(() => CompressionBrotli.DecompressFileBrotliDBreeze(input, output));
            Check(present ? File.ReadAllBytes(output).SequenceEqual(old) : !File.Exists(output));
            Reject<InvalidDataException>(() => CompressionBrotli.DecompressFileAsyncBrotliDBreeze(input, output, token.Token).GetAwaiter().GetResult());
            Check(present ? File.ReadAllBytes(output).SequenceEqual(old) : !File.Exists(output));
            Check(Directory.GetFiles(dir).Length == (present ? 2 : 1));
        }
        File.WriteAllBytes(input, packed);
        CompressionBrotli.DecompressFileBrotliDBreeze(input, output);
        Check(File.ReadAllBytes(output).SequenceEqual(data));
    }

    private sealed class Pieces(byte[] bytes, int size) : MemoryStream(bytes, false)
    {
        public override bool CanSeek => false;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default)
        {
            cancel.ThrowIfCancellationRequested();
            return ValueTask.FromResult(base.Read(buffer.Span[..Math.Min(size, buffer.Length)]));
        }
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    private static void Check(bool success, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!success) throw new Exception("Compressed stream check failed at line " + line);
    }
}
