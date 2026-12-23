using DBreeze.Utils;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;

internal static class BrotliFileTests
{
    private static readonly byte[] Previous = { 1, 2, 3, 4, 5 };

    internal static void Run(string root)
    {
        string dir = Directory.CreateDirectory(Path.Combine(root, "brotli-" + Guid.NewGuid().ToString("N"))).FullName;
        string source = Path.Combine(dir, "Вход-東京");
        string target = Path.Combine(dir, "Выход-β");
        string packed = Path.Combine(dir, "data.br");
        byte[] raw = new byte[1572865];
        new Random(53).NextBytes(raw);
        File.WriteAllBytes(source, raw);
        var cancelled = new CancellationToken(true);
        using var active = new CancellationTokenSource();

        foreach (bool present in new[] { false, true })
        {
            if (present) File.WriteAllBytes(target, Previous);
            foreach (int bad in new[] { -1, 4, int.MinValue, int.MaxValue })
            {
                var level = (CompressionLevel)bad;
                var error = Expect<ArgumentException>(() => CompressionBrotli.CompressFileBrotliDBreeze(source, target, level));
                Check(error.GetType() == typeof(ArgumentException) && error.ParamName == "compressionLevel");
                Preserved(target, present);
                Expect<ArgumentException>(() => Compress(source, target, cancelled, level));
                Preserved(target, present);
            }
            foreach (CompressionLevel level in Enum.GetValues<CompressionLevel>())
            {
                ExpectCancel(() => Compress(source, target, cancelled, level), cancelled);
                Preserved(target, present);
            }
            ExpectCancel(() => Decompress(source, target, cancelled), cancelled);
            Expect<FileNotFoundException>(() => Compress(packed, target, cancelled, (CompressionLevel)4));
            Expect<FileNotFoundException>(() => Decompress(packed, target, cancelled));
            Preserved(target, present);
        }

        // The token is live. A codec error before publication must not truncate an existing file.
        File.WriteAllBytes(packed, new byte[] { 255, 255, 255, 255, 255 });
        Expect<InvalidOperationException>(() => Decompress(packed, target, active.Token));
        Preserved(target, true);
        using (File.Open(target, FileMode.Open))
            Expect<IOException>(() => Compress(source, target, active.Token));
        Preserved(target, true);
        Expect<IOException>(() => Compress(source, source, active.Token));
        Check(File.ReadAllBytes(source).SequenceEqual(raw));

        foreach (int count in new[] { 0, 3, 131071, 131072, 131073, 1179647, 1179648, 1179649, raw.Length })
        {
            byte[] data = raw[..count];
            File.WriteAllBytes(source, data);
            File.WriteAllBytes(target, raw);
            Compress(source, packed, active.Token);
            Decompress(packed, target, active.Token);
            Check(File.ReadAllBytes(target).SequenceEqual(data));
            File.Delete(target);
            Decompress(packed, target, active.Token);
            Check(File.ReadAllBytes(target).SequenceEqual(data));
        }

        DuringWrite(dir, source, target, packed);
        if (OperatingSystem.IsWindows())
        {
            string alias = Path.Combine(dir, "alias");
            if (CreateHardLinkW(alias, target, IntPtr.Zero))
            {
                Compress(source, alias, active.Token);
                Check(File.ReadAllBytes(target).SequenceEqual(File.ReadAllBytes(packed)));
                Decompress(packed, alias, active.Token);
                Check(File.ReadAllBytes(target).SequenceEqual(raw));
                Expect<IOException>(() => Compress(target, alias, active.Token));
                Check(File.ReadAllBytes(target).SequenceEqual(raw));
            }
            else
            {
                int error = Marshal.GetLastWin32Error();
                if (error is not (1 or 5 or 50 or 1314))
                    throw new IOException("Cannot create test link, error " + error);
                Console.WriteLine("SKIP BrotliFileTests hard links (filesystem or permission)");
            }
        }
    }

    private static void DuringWrite(string dir, string source, string target, string packed)
    {
        var hooks = typeof(CompressionBrotli).Assembly.GetType("DBreeze.Storage.DurabilityTestHooks", true);
        var handler = hooks.GetField("Handler", BindingFlags.NonPublic | BindingFlags.Static);
        if (handler == null) return;
        var previous = handler.GetValue(null);
        try
        {
            foreach (string phase in new[] { "brotli.spill", "brotli.before-publish" })
            foreach (bool decode in new[] { true, false })
            foreach (bool present in new[] { true, false })
            {
                if (present) File.WriteAllBytes(target, Previous);
                else File.Delete(target);
                string[] before = Directory.GetFiles(dir).OrderBy(f => f).ToArray();
                using var token = new CancellationTokenSource();
                handler.SetValue(null, (Action<string>)(point =>
                {
                    if (point == phase) token.Cancel();
                }));
                if (decode) ExpectCancel(() => Decompress(packed, target, token.Token), token.Token);
                else ExpectCancel(() => Compress(source, target, token.Token), token.Token);
                Preserved(target, present);
                Check(before.SequenceEqual(Directory.GetFiles(dir).OrderBy(f => f)));
            }

            // A third party creates the missing path during the operation.
            using var active = new CancellationTokenSource();
            handler.SetValue(null, (Action<string>)(point =>
            {
                if (point == "brotli.before-publish") File.WriteAllBytes(target, Previous);
            }));
            Expect<IOException>(() => Compress(source, target, active.Token));
            Preserved(target, true);

            // Publication cannot report cancellation after modifying the destination.
            handler.SetValue(null, (Action<string>)(point =>
            {
                if (point == "brotli.publishing") active.Cancel();
            }));
            Decompress(packed, target, active.Token);
            Check(active.IsCancellationRequested && File.ReadAllBytes(target).SequenceEqual(File.ReadAllBytes(source)));
        }
        finally { handler.SetValue(null, previous); }
    }

    private static void Compress(string source, string target, CancellationToken token,
        CompressionLevel level = CompressionLevel.Fastest) =>
        CompressionBrotli.CompressFileAsyncBrotliDBreeze(source, target, token, level).GetAwaiter().GetResult();

    private static void Decompress(string source, string target, CancellationToken token) =>
        CompressionBrotli.DecompressFileAsyncBrotliDBreeze(source, target, token).GetAwaiter().GetResult();

    private static void Preserved(string target, bool present) =>
        Check(present ? File.ReadAllBytes(target).SequenceEqual(Previous) : !File.Exists(target));

    private static T Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T error) { return error; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    private static void ExpectCancel(Action action, CancellationToken token) =>
        Check(Expect<OperationCanceledException>(action).CancellationToken == token && token.IsCancellationRequested);

    private static void Check(bool ok)
    {
        if (!ok) throw new Exception("Brotli file result, contents or ownership mismatch.");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateHardLinkW(string file, string existing, IntPtr reserved);
}
