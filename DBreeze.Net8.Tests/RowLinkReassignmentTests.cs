using DBreeze;
using DBreeze.DataTypes;
using DBreeze.LianaTrie;
using DBreeze.Storage;
using DBreeze.Storage.RemoteInstance;
using DBreeze.Transactions;
using Mode = DBreeze.DBreezeConfiguration.eStorage;

internal static class RowLinkReassignmentTests
{
    private static readonly byte[] First = [10, 11, 12];
    private static readonly byte[] Second = [20, 21, 22, 23];
    private static readonly byte[] FirstKey = [1];
    private static readonly byte[] SecondKey = [2];

    private sealed class Loopback(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] request) => handler.ParseProtocol(request);
    }

    internal static void Run(string testRoot, Action<string, string, string> observe = null)
    {
        var failures = new List<string>();
        foreach (var storage in Enum.GetValues<Mode>())
        {
            string path = Directory.CreateDirectory(Path.Combine(testRoot, $"row-link-{storage}-{Guid.NewGuid():N}")).FullName;
            bool remote = storage == Mode.RemoteInstance;
            using var server = remote ? new RemoteTablesHandler(Directory.CreateDirectory(Path.Combine(path, "server")).FullName) : null;
            if (remote)
                Directory.CreateDirectory(Path.Combine(path, "server", "db"));
            using var config = new DBreezeConfiguration
            {
                Storage = storage,
                DBreezeDataFolderName = remote ? "db" : path,
                RICommunicator = remote ? new Loopback(server) : null
            };
            using var publicConfig = new DBreezeConfiguration
            {
                Storage = storage,
                DBreezeDataFolderName = remote ? "public-db" : Path.Combine(path, "public"),
                RICommunicator = config.RICommunicator
            };
            using DBreezeEngine engine = remote ? new DBreezeRemoteEngine(publicConfig) : new DBreezeEngine(publicConfig);
            Transaction Begin() => engine is DBreezeRemoteEngine remoteEngine ? remoteEngine.GetTransaction() : engine.GetTransaction();
            using (var seed = Begin())
            {
                seed.Insert("links", 1, First);
                seed.Insert("links", 2, Second);
                seed.Commit();
            }

            for (ushort width = 1; width <= 8; width++)
            {
                string file = remote ? $"db/{10000000 + width}" : Path.Combine(path, (10000000 + width).ToString());
                using var tree = new LTrie(new StorageLayer(file, new TrieSettings { POINTER_LENGTH = width }, config));
                tree.Add(FirstKey, First);
                tree.Add(SecondKey, Second);
                tree.Commit();
                var root = (LTrieRootNode)tree.GetTrieReadNode(out _);
                byte[] firstLink = tree.GetKey(FirstKey, true, true).LinkToValue.ToArray();
                byte[] secondLink = tree.GetKey(SecondKey, true, true).LinkToValue.ToArray();
                foreach (bool cache in new[] { false, true })
                    Exercise(tree, root, firstLink, secondLink, width, cache, $"{storage}/{width}/{cache}", Check);
            }

            foreach (bool prefixKey in new[] { false, true })
            {
                int number = prefixKey ? 10000101 : 10000102;
                string file = remote ? $"db/{number}" : Path.Combine(path, number.ToString());
                using var tree = new LTrie(new StorageLayer(file, new TrieSettings(), config));
                ExerciseLiveRoot(tree, prefixKey, $"{storage}/live/{(prefixKey ? "prefix" : "empty")}", Check);
            }

            using var tx = Begin();
            foreach (bool lazy in new[] { false, true })
            {
                tx.ValuesLazyLoadingIsOn = lazy;
                var point = tx.Select<int, byte[]>("links", 1);
                var forward = tx.SelectForward<int, byte[]>("links").First();
                var backward = tx.SelectBackward<int, byte[]>("links").First();
                Verify("point", point, First, 1);
                Verify("forward", forward, First, 1);
                Verify("backward", backward, Second, 2);
                Verify("direct", tx.SelectDirect<int, byte[]>("links", point.LinkToValue), First, 1);

                void Verify(string name, Row<int, byte[]> row, byte[] value, int key)
                {
                    string label = $"{storage}/public/{lazy}/{name}";
                    Check(label + "/key", key.ToString(), () => row.Key.ToString());
                    Check(label + "/exists", "True", () => row.Exists.ToString());
                    Check(label + "/first-value", Hex(value), () => Hex(row.Value));
                    Check(label + "/part", Hex(value[1..3]), () => Hex(row.GetValuePart(1, 2)));
                }
            }
        }

        if (failures.Count != 0)
            throw new InvalidOperationException($"{failures.Count} row link assertions failed.\n" + String.Join("\n", failures.Take(16)));

        void Check(string name, string expected, Func<string> read)
        {
            string actual;
            try { actual = read(); }
            catch (Exception ex) { actual = "!" + ex.GetType().Name; }
            if (observe != null)
                observe(name, expected, actual);
            else if (actual != expected)
                failures.Add($"{name} expected {expected}, got {actual}.");
        }
    }

    private static void ExerciseLiveRoot(LTrie tree, bool prefixKey, string prefix, Action<string, string, Func<string>> check)
    {
        byte[] key = prefixKey ? FirstKey : [];
        byte[] otherKey = prefixKey ? [1, 1] : SecondKey;
        byte[] original = tree.Add(key, First).ToArray();
        byte[] other = tree.Add(otherKey, Second).ToArray();
        tree.Commit();

        LTrieRow Point(bool lazy = true) => tree.GetKey(key, false, lazy);
        var point = Point();
        var peer = Point();
        var forward = tree.IterateForward(false, false).FirstOrDefault(row => row.Key.AsSpan().SequenceEqual(key));
        var backward = tree.IterateBackward(false, false).FirstOrDefault(row => row.Key.AsSpan().SequenceEqual(key));
        var rows = new[] { ("point", point), ("peer", peer), ("forward", forward), ("backward", backward) };
        var retained = rows.Select(pair => pair.Item2?.LinkToValue).ToArray();
        for (int i = 0; i < rows.Length; i++)
        {
            var (name, row) = rows[i];
            Observe($"{name}/old-link", Hex(original), () => Hex(retained[i]));
            Observe($"{name}/old-value", Hex(First), () => Hex(row?.GetFullValue(false)));
        }
        Observe("independent-point-arrays", "True", () => (!ReferenceEquals(retained[0], retained[1])).ToString());

        var untouchedRaw = Point();
        var untouchedTyped = new Row<byte[], byte[]>(Point(), tree, false);
        var typedLink = new Row<byte[], byte[]>(Point(), tree, false);
        var typedLoaded = new Row<byte[], byte[]>(Point(), tree, false);
        var fullRead = Point();
        var partialRead = Point();
        var eagerPoint = Point(lazy: false);
        Observe("unconsumed-typed-exists", "True", () => untouchedTyped.Exists.ToString());
        Observe("unconsumed-typed-key", Hex(key), () => Hex(untouchedTyped.Key));
        Observe("typed-link-before-growth", Hex(Pad(original, 8)), () => Hex(typedLink.LinkToValue));
        Observe("typed-loaded-before-growth", Hex(First), () => Hex(typedLoaded.Value));
        Observe("raw-full-before-growth", Hex(First), () => Hex(fullRead.GetFullValue(false)));
        Observe("raw-partial-before-growth", "0B0C", () => Hex(partialRead.GetPartialValue(1, 2, false)));

        byte[] expanded = Enumerable.Repeat((byte)0x45, 80).ToArray();
        byte[] moved = tree.Add(key, expanded).ToArray();
        Observe("writer-moved", "True", () => (!moved.AsSpan().SequenceEqual(original)).ToString());
        Observe("writer-new-draft", Hex(expanded), () => Hex(Point().GetFullValue(false)));
        Observe("unconsumed-raw-after-growth", Hex(expanded), () => Hex(untouchedRaw.GetFullValue(false)));
        Observe("unconsumed-typed-after-growth", Hex(expanded), () => Hex(untouchedTyped.Value));
        Observe("typed-link-after-growth", Hex(First), () => Hex(typedLink.Value));
        Observe("typed-loaded-after-growth", Hex(First), () => Hex(typedLoaded.Value));
        Observe("raw-full-after-growth", Hex(First), () => Hex(fullRead.GetFullValue(false)));
        Observe("raw-partial-after-growth", Hex(First), () => Hex(partialRead.GetFullValue(false)));
        Observe("raw-eager-after-growth", Hex(First), () => Hex(eagerPoint.GetFullValue(false)));
        foreach (var (name, row) in rows)
        {
            Observe($"{name}/retained-link", Hex(original), () => Hex(row?.LinkToValue));
            Observe($"{name}/retained-value", Hex(First), () => Hex(row?.GetFullValue(false)));
        }
        tree.Commit();

        var edited = Point();
        var independent = Point();
        byte[] editedLink = edited.LinkToValue;
        Observe("edit-initial-value", Hex(expanded), () => Hex(edited.GetFullValue(false)));
        other.AsSpan().CopyTo(editedLink);
        Observe("edit-own-value", Hex(Second), () => Hex(edited.GetFullValue(false)));
        Observe("edit-peer-link", Hex(moved), () => Hex(independent.LinkToValue));
        Observe("edit-peer-value", Hex(expanded), () => Hex(independent.GetFullValue(false)));
        Observe("edit-fresh-link", Hex(moved), () => Hex(Point().LinkToValue));
        Observe("edit-fresh-value", Hex(expanded), () => Hex(Point().GetFullValue(false)));
        Observe("edit-other-value", Hex(Second), () => Hex(tree.GetKey(otherKey, false, true).GetFullValue(false)));

        void Observe(string field, string expected, Func<string> read) => check($"{prefix}/{field}", expected, read);
    }

    private static void Exercise(LTrie tree, LTrieRootNode root, byte[] first, byte[] second, int width, bool cache,
        string prefix, Action<string, string, Func<string>> check)
    {
        LTrieRow Make(byte[] pointer) => new(root) { LinkToValue = pointer };
        LTrieRow Point(bool lazy) => tree.GetKey(FirstKey, cache, lazy);

        var row = Make(first);
        Observe("manual-full", "first", Hex(First), () => Hex(row.GetFullValue(cache)));
        Observe("manual-full", "first-length", "3", () => row.ValueFullLength.ToString());
        Relink("manual-full", row, second, Second);

        row = Make(first);
        Observe("manual-part", "first", "0B0C", () => Hex(row.GetPartialValue(1, 2, cache)));
        Observe("manual-part", "first-length", "3", () => row.ValueFullLength.ToString());
        Relink("manual-part", row, second, Second, partFirst: true);

        row = Point(false);
        Observe("point-eager", "preloaded", "True", () => row.ValueIsReadOut.ToString());
        Observe("point-eager", "first", Hex(First), () => Hex(row.Value));
        Relink("point-eager", row, second, Second, partFirst: true);
        Observe("point-eager", "key", "01", () => Hex(row.Key));

        row = Point(true);
        Relink("point-lazy", row, second, Second);
        Observe("point-lazy", "key", "01", () => Hex(row.Key));

        var forward = tree.IterateForward(cache, false).First();
        Observe("forward-eager", "first", Hex(First), () => Hex(forward.Value));
        Relink("forward-eager", forward, second, Second);
        var backward = tree.IterateBackward(cache, false).First();
        Observe("backward-eager", "first", Hex(Second), () => Hex(backward.Value));
        Relink("backward-eager", backward, first, First, partFirst: true);

        row = Point(true);
        var typed = new Row<byte[], byte[]>(row, tree, cache);
        Observe("typed", "first", Hex(First), () => Hex(typed.Value));
        Set("typed", row, second);
        Observe("typed", "part", "1516", () => Hex(typed.GetValuePart(1, 2)));
        Observe("typed", "full", Hex(Second), () => Hex(typed.Value));
        Observe("typed", "length", "4", () => row.ValueFullLength.ToString());
        Observe("typed", "key", "01", () => Hex(typed.Key));
        Observe("typed", "exists", "True", () => typed.Exists.ToString());
        Observe("typed", "link", Hex(Pad(second, 8)), () => Hex(typed.LinkToValue));

        foreach (var (name, link) in new (string, byte[])[] { ("absent-null", null), ("absent-empty", []), ("absent-zero", new byte[width]) })
        {
            var loaded = Point(false);
            var wrapped = new Row<byte[], byte[]>(loaded, tree, cache);
            Set(name, loaded, link);
            Observe(name, "link", Hex(link), () => Hex(loaded.LinkToValue));
            Observe(name, "exists", "False", () => loaded.Exists.ToString());
            Observe(name, "full", "null", () => Hex(loaded.GetFullValue(cache)));
            Observe(name, "part", "null", () => Hex(loaded.GetPartialValue(1, 2, cache)));
            Observe(name, "length", "0", () => loaded.ValueFullLength.ToString());
            Observe(name, "typed-value", "null", () => Hex(wrapped.Value));
            Observe(name, "typed-exists", "True", () => wrapped.Exists.ToString());
            Relink(name + "-restore", loaded, second, Second);
        }

        if (width is 1 or 5 or 8)
        {
            foreach (int length in Enumerable.Range(1, 8).Append(9).Append(65538))
                Relink($"leading-zero-{length}", Point(false), Pad(second, length), Second);
        }

        if (width != 5)
            return;

        foreach (string source in new[] { "setter-input", "raw-getter", "typed-link", "same-array" })
        {
            var editable = Point(true);
            var wrapper = new Row<byte[], byte[]>(editable, tree, cache);
            byte[] updated;
            if (source is "setter-input" or "same-array")
            {
                updated = first.ToArray();
                Set(source, editable, updated);
            }
            else if (source == "typed-link")
            {
                Set(source, editable, Pad(first, 8));
                updated = wrapper.LinkToValue;
            }
            else
                updated = editable.LinkToValue;

            Observe(source, "first", Hex(First), () => Hex(wrapper.Value));
            Pad(second, updated.Length).CopyTo(updated, 0);
            if (source == "same-array")
                Set(source + "-repeat", editable, updated);
            Observe(source, "edited-value", Hex(Second), () => Hex(wrapper.Value));
            Observe(source, "edited-part", "1516", () => Hex(wrapper.GetValuePart(1, 2)));
            Array.Clear(updated);
            Observe(source, "zero-exists", "False", () => editable.Exists.ToString());
            Observe(source, "zero-value", "null", () => Hex(wrapper.Value));
        }

        foreach (var (name, link, exists) in new (string, byte[], bool)[]
        {
            ("long-zero", new byte[65536], false),
            ("long-valid", Pad(second, 65538), true),
            ("signed-overflow", [0x80, 0, 0, 0, 0, 0, 0, 0], false),
            ("unsigned-overflow", [1, 0, 0, 0, 0, 0, 0, 0, 0], false)
        })
        {
            var invalid = Point(false);
            Set(name, invalid, link);
            Observe(name, "retained-link", "True", () => ReferenceEquals(invalid.LinkToValue, link).ToString());
            Observe(name, "exists", exists.ToString(), () => invalid.Exists.ToString());
        }

        void Set(string scenario, LTrieRow subject, byte[] link) => Observe(scenario, "assignment", "ok", () =>
        {
            subject.LinkToValue = link;
            return "ok";
        });

        void Relink(string scenario, LTrieRow subject, byte[] link, byte[] expected, bool partFirst = false)
        {
            Set(scenario, subject, link);
            if (link.Length > 8)
                Observe(scenario, "link", "True", () => ReferenceEquals(subject.LinkToValue, link).ToString());
            else
                Observe(scenario, "link", Hex(link), () => Hex(subject.LinkToValue));
            Observe(scenario, "exists", "True", () => subject.Exists.ToString());
            Observe(scenario, "unloaded", "False", () => subject.ValueIsReadOut.ToString());
            Observe(scenario, "reset-start", "-1", () => subject.ValueStartPointer.ToString());
            Observe(scenario, "reset-length", "0", () => subject.ValueFullLength.ToString());
            if (partFirst) Part();
            Observe(scenario, "full", Hex(expected), () => Hex(subject.GetFullValue(cache)));
            if (!partFirst) Part();
            Observe(scenario, "length", expected.Length.ToString(), () => subject.ValueFullLength.ToString());

            void Part() => Observe(scenario, "part", Hex(expected[1..3]), () => Hex(subject.GetPartialValue(1, 2, cache)));
        }

        void Observe(string scenario, string field, string expected, Func<string> read) => check($"{prefix}/{scenario}/{field}", expected, read);
    }

    private static byte[] Pad(byte[] link, int length)
    {
        int significant = Array.FindIndex(link, value => value != 0);
        var padded = new byte[length];
        link.AsSpan(significant).CopyTo(padded.AsSpan(length - (link.Length - significant)));
        return padded;
    }

    private static string Hex(byte[] value) => value == null ? "null" : Convert.ToHexString(value);
}
