using DBreeze.Utils;
using Key = (int A, int B, int C);
using Pair = ((int A, int B, int C) Key, string Value);

internal static class MultiKeyLoadTests
{
    private static void Check(bool state, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!state) throw new Exception($"MultiKey load check at line {line}");
    }

    private static void Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    internal static void Run()
    {
        var encode = MultiKeyDictionary.ByteArraySerializator;
        var decode = MultiKeyDictionary.ByteArrayDeSerializator;
        try
        {
            var a = new MultiKeyDictionary<Key, string>();
            var b = new MultiKeySortedDictionary<Key, string>();
            using var c = new MultiKeyConcurrentSortedDictionary<Key, string>();
            CheckLoad(a.Add, a.GetAll, a.GetByKeyStart, a.Remove, a.Deserialize, a.Clear, () => a.Count);
            CheckLoad(b.Add, b.GetAll, b.GetByKeyStart, b.Remove, b.Deserialize, b.Clear, () => b.Count);
            CheckLoad(c.Add, c.GetAll, c.GetByKeyStart, c.Remove, c.Deserialize, c.Clear, () => c.Count);
            CheckInvalidRow();
            CheckConcurrent();
            Unsupported<ValueTuple>();
            Unsupported<ValueTuple<int>>();
            Unsupported<Tuple<int, int>>();
            Unsupported<(int,int,int,int,int,int,int,int,int,int,int,int,int,int,int,int,int)>();
            var wide = new MultiKeyDictionary<(int,int,int,int,int,int,int,int), string>();
            wide.Add((1,2,3,4,5,6,7,8), "last");
            Check(wide.GetByKeyStart(1,2,3,4,5,6,7,8).Single().Item2 == "last");
            Check(!wide.GetByKeyStart(1,2,3,4,5,6,7,8,9).Any());
        }
        finally
        {
            MultiKeyDictionary.ByteArraySerializator = encode;
            MultiKeyDictionary.ByteArrayDeSerializator = decode;
        }
    }

    private static void Unsupported<K>() where K : System.Runtime.CompilerServices.ITuple
    {
        Expect<NotSupportedException>(() => new MultiKeyDictionary<K, string>());
        Expect<NotSupportedException>(() => new MultiKeySortedDictionary<K, string>());
        Expect<NotSupportedException>(() => new MultiKeyConcurrentSortedDictionary<K, string>().Dispose());
    }

    private static void CheckLoad(Action<Key,string> add, Func<IEnumerable<Pair>> all,
        Func<object[], IEnumerable<Pair>> prefix, Action<object[]> remove, Action<byte[]> load,
        Action clear, Func<long> count)
    {
        void TooLong()
        {
            Check(!prefix([1, 2, -99, 0]).Any() && !prefix([1, 2, 3, 0]).Any());
            Expect<ArgumentException>(() => remove([1, 2, 3, 0]));
            Expect<ArgumentNullException>(() => remove(null));
        }
        TooLong();
        add((1,2,3), "a");
        add((1,2,4), "b");
        add((1,3,5), "c");
        TooLong();
        Check(prefix([1,2]).Count() == 2 && prefix([1,2,4]).Single().Value == "b");
        Check(prefix(null).Count() == 3 && prefix([]).Count() == 3);
        remove([]);
        Pair[] original = [((1,2,3),"a"), ((1,2,4),"b"), ((1,3,5),"c")];
        void Preserved() => Check(count() == 3 && all().SequenceEqual(original));
        Preserved();
        MultiKeyDictionary.ByteArrayDeSerializator = null;
        load([]);
        Preserved();
        MultiKeyDictionary.ByteArrayDeSerializator = (_,_) => throw new EndOfStreamException();
        Expect<EndOfStreamException>(() => load([]));
        Preserved();
        MultiKeyDictionary.ByteArrayDeSerializator = (_,_) => null;
        Expect<InvalidDataException>(() => load([]));
        Preserved();
        MultiKeyDictionary.ByteArrayDeSerializator = (_,_) => new object();
        Expect<InvalidCastException>(() => load([]));
        Preserved();

        IEnumerable<Pair> Broken(bool failOnDispose)
        {
            try
            {
                yield return ((3,4,5), "abc");
                Preserved();
                if (!failOnDispose) throw new EndOfStreamException();
            }
            finally
            {
                if (failOnDispose) throw new EndOfStreamException();
            }
        }
        foreach (bool onDispose in new[] { false, true })
        {
            MultiKeyDictionary.ByteArrayDeSerializator = (_,_) => Broken(onDispose);
            Expect<EndOfStreamException>(() => load([1]));
            Preserved();
        }

        MultiKeyDictionary.ByteArrayDeSerializator = (bytes,type) =>
        {
            Check(type == typeof(IEnumerable<Pair>) && bytes.SequenceEqual(new byte[] { 1 }));
            return new Pair[] { ((9,8,7),"first"), ((9,8,7),"last"), ((9,8,8),null) };
        };
        load([1]);
        Check(count() == 2 && all().SequenceEqual(new Pair[] { ((9,8,7),"last"), ((9,8,8),null) }));
        remove([9]);
        Check(count() == 0);
        TooLong();
        add((1,2,3), "old");
        MultiKeyDictionary.ByteArrayDeSerializator = (_,_) => Array.Empty<Pair>();
        load(null);
        Check(count() == 0 && !all().Any());
        clear();
        TooLong();
    }

    private static void CheckInvalidRow()
    {
        var a = new MultiKeyDictionary<(int,string), int>();
        var b = new MultiKeySortedDictionary<(int,string), int>();
        using var c = new MultiKeyConcurrentSortedDictionary<(int,string), int>();
        a.Add((1,"a"), 4);
        b.Add((1,"a"), 4);
        c.Add((1,"a"), 4);
        MultiKeyDictionary.ByteArrayDeSerializator = (_,_) =>
            new ((int,string), int)[] { ((2,"ok"), 7), ((3,null), 9) };
        Expect<Exception>(() => a.Deserialize([]));
        Expect<Exception>(() => b.Deserialize([]));
        Expect<ArgumentNullException>(() => c.Deserialize([]));
        Check(a.GetAll().Single().Item2 == 4 && b.GetAll().Single().Item2 == 4 && c.GetAll().Single().Item2 == 4);
    }

    private static void CheckConcurrent()
    {
        using var c = new MultiKeyConcurrentSortedDictionary<Key, string>();
        c.Add((1, 2, 3), "old");
        IEnumerable<Pair> captured = null;
        MultiKeyDictionary.ByteArraySerializator = data =>
        {
            captured = (IEnumerable<Pair>)data;
            Check(c.Count == 1);
            c.Add((4,5,6), "later");
            return [42];
        };
        Check(c.Serialize().Single() == 42 && c.Count == 2);
        Check(captured.Single().Value == "old");
        using var started = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        IEnumerable<Pair> Read()
        {
            yield return ((7,8,9), "first");
            Check(c.Count == 2);
            started.Set();
            Check(resume.Wait(TimeSpan.FromSeconds(10)));
            yield return ((8,9,0), "second");
        }
        MultiKeyDictionary.ByteArrayDeSerializator = (_,_) => Read();
        var load = Task.Run(() => c.Deserialize([]));
        try
        {
            Check(started.Wait(TimeSpan.FromSeconds(10)));
            Check(c.GetAll().Select(x => x.Item2).SequenceEqual(new[] { "old", "later" }));
        }
        finally { resume.Set(); load.GetAwaiter().GetResult(); }
        Check(c.GetAll().Select(x => x.Item2).SequenceEqual(new[] { "first", "second" }));
        Check(captured.Single().Value == "old");
    }
}
