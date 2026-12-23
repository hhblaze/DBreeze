using DBreeze.Utils;
using Key = (int? A, int? B, int? C);
using Pair = ((int? A, int? B, int? C) Key, int Value);

internal static class MultiKeyCopyTests
{
    private static void Check(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!ok) throw new Exception($"MultiKey regression at {line}.");
    }

    private static byte[] Encode(object data)
    {
        var encoder = new Biser.Encoder();
        foreach (var (key, value) in (IEnumerable<Pair>)data)
            encoder.Add(key.A.Value).Add(key.B.Value).Add(key.C.Value).Add(value);
        return encoder.Encode();
    }

    internal static void Run()
    {
        var saved = MultiKeyDictionary.ByteArraySerializator;
        try
        {
            MultiKeyDictionary.ByteArraySerializator = Encode;
            Copies();
            foreach (int existing in new[] { 0, 1, 2 })
            {
                var plain = new MultiKeyDictionary<Key, int>();
                var sorted = new MultiKeySortedDictionary<Key, int>();
                using var shared = new MultiKeyConcurrentSortedDictionary<Key, int>();
                Reject(existing, plain.Add, plain.GetAll, plain.GetByKeyStart, plain.Serialize, () => plain.Count);
                Reject(existing, sorted.Add, sorted.GetAll, sorted.GetByKeyStart, sorted.Serialize, () => sorted.Count);
                Reject(existing, shared.Add, shared.GetAll, shared.GetByKeyStart, shared.Serialize, () => shared.Count, true);
            }
            var deep = new MultiKeySortedDictionary<(int,int,int,int,int,int,int,int,int,int,int,int,int,int,int,int), string>();
            var key = (1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16);
            deep.Add(key, null);
            Check(deep.CloneMultiKeySortedDictionary().GetAll().Single() == (key, (string)null));
            var values = new MultiKeyDictionary<(int, int), List<int>>();
            var list = new List<int> { 7 };
            values.Add((1, 1), list);
            values.Add((1, 2), list);
            var cloned = values.CloneMultiKeyDictionary();
            var first = cloned.Get((1, 1));
            Check(first.Count == 1 && first[0] == 7 && !ReferenceEquals(first, list));
            Check(ReferenceEquals(first, cloned.Get((1, 2))));
            Parallel.For(0, 32, i =>
            {
                var map = new MultiKeyDictionary<(Guid, long), int>();
                map.Add((Guid.Empty, i), i);
                Check(map.GetAll().Single() == ((Guid.Empty, (long)i), i));
            });
        }
        finally { MultiKeyDictionary.ByteArraySerializator = saved; }
    }

    private static void Copies()
    {
        var plain = new MultiKeyDictionary<Key, int>();
        var sorted = new MultiKeySortedDictionary<Key, int>();
        foreach (int i in new[] { 3, 1, 2 })
        {
            plain.Add((2, i, 9), i);
            sorted.Add((2, i, 9), i);
        }

        // Serialize must work as the very first operation on a copy.
        var a = plain.CloneMultiKeyDictionary();
        var b = sorted.CloneMultiKeySortedDictionary();
        Check(a.Serialize().SequenceEqual(plain.Serialize()));
        Check(b.Serialize().SequenceEqual(sorted.Serialize()));
        Check(a.Count == 3 && a.GetAll().SequenceEqual(plain.GetAll()));
        Check(b.Count == 3 && b.GetAll().SequenceEqual(sorted.GetAll()));
        Check(a.GetByKeyStart(2, 1).Single() == ((2, 1, 9), 1));
        Check(b.GetByKeyStart(2, 3).Single() == ((2, 3, 9), 3));
        var graph = new[] { sorted, sorted }.CloneByExpressionTree();
        Check(ReferenceEquals(graph[0], graph[1]) && graph[0].Serialize().SequenceEqual(b.Serialize()));
        a.Clear();
        b.Clear();
        a.Add((4, 5, 6), 7);
        b.Add((4, 5, 6), 7);
        Check(a.Serialize().SequenceEqual(b.Serialize()));
        Check(plain.Count == 3 && sorted.Count == 3);
    }

    private static void Reject(int existing, Action<Key, int> add, Func<IEnumerable<Pair>> all,
        Func<object[], IEnumerable<Pair>> prefix, Func<byte[]> serialize, Func<long> count, bool concurrent = false)
    {
        if (existing != 0) add((8, 3, 1), 8);
        if (existing == 2) add((8, 4, 2), 9);
        var rows = all().ToArray();
        foreach (Key bad in new Key[] { (null, 2, 1), (2, null, 1), (2, 2, null), (8, 1, null) })
        {
            try { add(bad, 99); throw new InvalidOperationException("Accepted a null component."); }
            catch (Exception e) when (e.GetType() == (concurrent ? typeof(ArgumentNullException) : typeof(Exception))) { }
            Check(count() == existing && all().SequenceEqual(rows));
        }

        add((1, 1, 1), 11);
        Check(!prefix(new object[] { 2, null }).Any());
        add((2, 1, 1), 21);
        add((2, 2, 3), 22);
        add((2, 1, 1), 31);
        Check(count() == existing + 3);
        Pair[] expected = [((1,1,1),11), ((2,1,1),31), ((2,2,3),22)];
        Check(all().Where(p => p.Key.A != 8).SequenceEqual(expected));
        Check(prefix(new object[] { 2 }).SequenceEqual(expected.Skip(1)));
        Check(serialize().SequenceEqual(Encode(all())));
    }
}
