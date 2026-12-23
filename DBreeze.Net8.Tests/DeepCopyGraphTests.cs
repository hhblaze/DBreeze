using DBreeze.Utils;
using System.Runtime.CompilerServices;

internal static class DeepCopyGraphTests
{
    private sealed class Node
    {
        public Node Next;
        public object Payload;
        public Action Handler;
    }

    private sealed class Owner
    {
        // The key's hash depends on a field which is copied after these two containers.
        public Dictionary<Owner, object> Index = new();
        public HashSet<Owner> Entries = new();
        public object Token = new();
        public override int GetHashCode() => RuntimeHelpers.GetHashCode(Token);
    }

    private sealed class TestComparer : IEqualityComparer<Node>
    {
        public bool Fail;
        public bool Equals(Node a, Node b) => ReferenceEquals(a, b);
        public int GetHashCode(Node key) => Fail ? throw new ApplicationException("test") : RuntimeHelpers.GetHashCode(key);
    }

    private static void Check(bool success, [CallerLineNumber] int line = 0)
    {
        if (!success) throw new Exception($"Deep copy check failed at line {line}");
    }

    private static T Copy<T>(T source, bool clone, Dictionary<object, object> map = null) =>
        clone ? source.CloneByExpressionTree(map) : source.DeepCopyByExpressionTree(map);

    internal static void Run()
    {
        foreach (bool clone in new[] { false, true })
        {
            Flat(clone);
            Arrays(clone);
        }
        Published();
    }

    internal static void Published()
    {
        foreach (bool clone in new[] { false, true })
        {
            Keys(clone);
            Aliases(clone);
            Retry(clone);
        }
    }

    private static void Flat(bool clone)
    {
        int[] values = [1, 2, 3];
        var copied = Copy(values, clone);
        Check(copied != values && copied.SequenceEqual(values));
        Check(Copy<int[]>(null, clone) == null);
        int[] replacement = [9];
        var memo = new Dictionary<object, object>(ReferenceEqualityComparer.Instance) { [values] = replacement };
        Check(Copy(values, clone, memo) == replacement);
        var bounds = Array.CreateInstance(typeof(int), [2, 2], [-3, int.MaxValue - 1]);
        var matrix = (int[,])bounds;
        matrix[-3, int.MaxValue] = 27;
        var other = Copy(matrix, clone);
        Check(other != matrix && other[-3, int.MaxValue] == 27);
        var policy = EqualityComparer<int>.Create((a, b) => a % 10 == b % 10, x => x % 10);
        var map = new Dictionary<int, int>(policy) { [1] = 17 };
        var set = new HashSet<int>(policy) { 1 };
        var keys = map.Keys;
        var mapCopy = Copy(map, clone);
        var setCopy = Copy(set, clone);
        Check(mapCopy[11] == 17 && setCopy.Contains(11));
        Check(mapCopy.Comparer == policy && setCopy.Comparer == policy);
        Check(mapCopy.Remove(11) && setCopy.Remove(11) && keys.Count == 1 && set.Contains(1));
    }

    private static void Arrays(bool clone)
    {
        foreach (var low in new[] { 0, 1, -1, int.MinValue, int.MaxValue - 1 })
        foreach (int rank in new[] { 1, 2, 4 })
        {
            var lower = new int[rank];
            lower[^1] = low;
            int[] shape = Enumerable.Repeat(2, rank).ToArray();
            var array = Array.CreateInstance(typeof(object), shape, lower);
            var first = new[] { 123 };
            var last = lower.Select(x => x + 1).ToArray();
            array.SetValue(first, lower);
            array.SetValue(first, last);
            object[] parent = [array, first, array];
            var map = new Dictionary<object, object>(ReferenceEqualityComparer.Instance);
            var result = Copy(parent, clone, map);
            var child = (Array)result[0];
            Check(!ReferenceEquals(array, child) && ReferenceEquals(child, result[2]));
            Check(ReferenceEquals(child, Copy(array, !clone, map)));
            Check(ReferenceEquals(result, Copy(parent, !clone, map)));
            Check(ReferenceEquals(child.GetValue(lower), result[1]) && ReferenceEquals(child.GetValue(last), result[1]));
            Check(child.GetLowerBound(rank - 1) == low && child.GetLength(rank - 1) == 2);
            first[0]++;
            Check(((int[])result[1])[0] == 123 && map.Count == 3);
        }

        var empty = Array.CreateInstance(typeof(Node), [0, 17], [-3, 5]);
        var copy = Copy(empty, clone);
        Check(copy.Length == 0 && copy.GetLowerBound(0) == -3 && copy.GetLowerBound(1) == 5);
        var loop = Array.CreateInstance(typeof(object), [1, 1], [-7, 5]);
        loop.SetValue(loop, -7, 5);
        var cycle = Copy(loop, clone);
        Check(ReferenceEquals(cycle, cycle.GetValue(-7, 5)));
    }

    private static void Aliases(bool clone)
    {
        object item = new(), other = new(), replacement = new();
        var map = new Dictionary<object, object>(ReferenceEqualityComparer.Instance) { [other] = replacement };
        object[] source = [item, other, item, null, other];
        var result = Copy(source, clone, map);
        Check(!ReferenceEquals(item, result[0]) && ReferenceEquals(result[0], result[2]));
        Check(result[3] == null && ReferenceEquals(replacement, result[1]) && ReferenceEquals(result[1], result[4]));
        Check(ReferenceEquals(map[item], result[0]) && ReferenceEquals(Copy(item, !clone, map), result[0]));
        map[item] = replacement;
        Check(ReferenceEquals(Copy(item, !clone, map), replacement) && !ReferenceEquals(result[0], replacement));
        var n = new Node { Handler = () => { }, Payload = item };
        n.Next = n;
        var target = Copy(n, clone);
        Check(target.Next == target && target != n && target.Handler == null && n.Handler != null);
    }

    private static void Keys(bool clone)
    {
        var node = new Node();
        var map = new Dictionary<Node, object> { [node] = node };
        node.Payload = map;
        var copy = Copy(map, clone);
        var key = copy.Keys.Single();
        Check(key != node && copy.ContainsKey(key) && !copy.ContainsKey(node));
        Check(ReferenceEquals(copy[key], key) && ReferenceEquals(key.Payload, copy));
        var set = new HashSet<Node> { node };
        var seen = Copy(set, clone);
        Check(seen.Contains(seen.Single()) && !seen.Contains(node));
        var owner = new Owner();
        owner.Index.Add(owner, owner);
        owner.Entries.Add(owner);
        var parent = Copy(owner, clone);
        Check(!ReferenceEquals(parent.Token, owner.Token));
        Check(parent.Entries.Contains(parent) && ReferenceEquals(parent.Index[parent], parent));
        var named = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase) { ["A"] = [17] };
        var nameCopy = Copy(named, clone);
        Check(nameCopy["a"][0] == 17 && nameCopy["a"] != named["A"]);
        var tuple = new Dictionary<(int, Node), int> { [(42, node)] = 9 };
        var tuples = Copy(tuple, clone);
        Check(tuples[tuples.Keys.Single()] == 9 && tuples.Keys.Single().Item2 != node);
        var tokens = new Dictionary<object, object>(ReferenceEqualityComparer.Instance);
        var token = new object();
        tokens[token] = tokens;
        var graph = Copy(new object[] { tokens, token, tokens }, clone);
        Check(ReferenceEquals(graph[0], graph[2]));
        Check(ReferenceEquals(((Dictionary<object, object>)graph[0])[graph[1]], graph[0]));
        var numbers = new Dictionary<int, int> { [2] = 4, [3] = 9 };
        Copy(numbers, clone).Remove(2);
        Check(numbers[2] == 4);
    }

    private static void Retry(bool clone)
    {
        var first = new Node();
        var second = new Node();
        var replacement = new Node();
        var memo = new Dictionary<object, object>(ReferenceEqualityComparer.Instance)
            { [first] = replacement, [second] = replacement };
        var dict = new Dictionary<Node, int> { [first] = 1, [second] = 2 };
        foreach (object source in new object[] { dict, new HashSet<Node> { first, second } })
        {
            // Exercise rollback across multiple expansions of the tracked keys.
            object[] root = [new object(), source, .. Enumerable.Range(0, 130).Select(_ => new object())];
            try { Copy(root, clone, memo); throw new Exception("Collapsed keys accepted"); }
            catch (ArgumentException) { }
            Check(memo.Count == 2 && memo[first] == replacement && memo[second] == replacement);
        }
        memo.Remove(second);
        var retry = Copy(dict, !clone, memo);
        Check(retry.Count == 2 && retry[replacement] == 1 && retry[(Node)memo[second]] == 2);
        var comparer = new TestComparer();
        var index = new Dictionary<Node, int>(comparer) { [first] = 12 };
        var parent = new Node { Payload = index };
        comparer.Fail = true;
        memo.Clear();
        try { Copy(parent, clone, memo); throw new Exception("Comparer exception swallowed"); }
        catch (ApplicationException) { }
        Check(memo.Count == 0);
        comparer.Fail = false;
        var detached = Copy(parent, clone, memo);
        var rebuilt = (Dictionary<Node, int>)detached.Payload;
        Check(!ReferenceEquals(detached, parent) && rebuilt[(Node)memo[first]] == 12);
    }
}
